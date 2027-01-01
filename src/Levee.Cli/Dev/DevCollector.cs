using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Cli;

/// <summary>
/// The checkout's dev collector, run by <c>dotnet levee dev</c> and never by a Host: what each Host it runs did (its calls,
/// its captured sends), kept in rings for the CLI and the UI to read. It listens on 127.0.0.1 alone, at a port the system
/// picks, and every request needs the run's token (a Host holds only its own credential, <see cref="HostCredential"/>, which
/// reaches only what a Host sends, <see cref="HostRoute"/>): as a bearer (the CLI), or as the session cookie a one-time
/// launch URL sets in a browser, on an origin of the checkout's own (<see cref="BrowserHost"/>) so no app's cookies
/// pile up beside it. A request that changes anything, from a browser, needs its own origin and the session's
/// antiforgery header besides; from the CLI, no origin. A route mapped here later is held to all of it without asking.
/// </summary>
internal sealed class DevCollector : IAsyncDisposable
{
    /// <summary>The collector's own routes, then each feature's: a feature adds its <c>Map</c> here.</summary>
    private static readonly Action<IEndpointRouteBuilder, DevCollector>[] Features = [DevCollectorRoutes.Map, DevInbound.Map, DevJobsRoutes.Map, DevSignInRoutes.Map, DevStandInRoutes.Map, DevUi.Map, DevPlayground.Map];

    internal const string Cookie = "levee";

    internal const string Antiforgery = "X-Levee-Antiforgery";

    internal static readonly TimeSpan LaunchLifetime = TimeSpan.FromSeconds(60);

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _launches = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _sessions = new(StringComparer.Ordinal);
    private readonly byte[] _token;

    private DevCollector(WebApplication app, string root, string token, DevRun run, int traces, int sends, IDevQueue? queue)
    {
        _app = app;
        Root = root;
        Token = token;
        _token = Encoding.UTF8.GetBytes(token);
        Run = run;
        Traces = new DevRing<DevTrace>(traces);
        Sends = new DevRing<DevSend>(sends);
        Queue = queue ?? new DevQueues(root, run, new DevDatabase.Cli());
    }

    public string Root { get; }

    public string Token { get; }

    public DevRun Run { get; }

    public DevRing<DevTrace> Traces { get; }

    public DevRing<DevSend> Sends { get; }

    /// <summary>The checkout's job queue, as the jobs routes read it.</summary>
    public IDevQueue Queue { get; }

    /// <summary>Who the next sign-in through a Host's dev provider is, as <c>dotnet levee dev signin</c> armed it.</summary>
    public DevSignInArming SignIns { get; } = new(TimeProvider.System);

    /// <summary>The stand-ins' state every Host of the run reads and writes.</summary>
    public DevStandInState StandIns { get; } = new();

    public int Port { get; private set; }

    /// <summary>Where a Host and the CLI reach it: the one URL handed out, checked as <see cref="DevShapes.Loopback"/>.</summary>
    public Uri Url => new($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}/");

    /// <summary>
    /// The browser's host: the checkout's own under <c>collector.localhost</c>, which browsers resolve to loopback. Two
    /// checkouts' collectors never share a cookie, and a web's named origin (<c>&lt;name&gt;.localhost</c>, one label) can't
    /// be one of them.
    /// </summary>
    public string BrowserHost => BrowserHostOf(Root);

    public string BrowserOrigin => $"http://{BrowserHost}:{Port.ToString(CultureInfo.InvariantCulture)}";

    internal static string BrowserHostOf(string root) =>
        $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..8]}.collector.localhost";

    /// <summary>A new run's token: what the CLI carries to the collector, and each Host's credential is made from.</summary>
    internal static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// What dev hands one Host in place of the run's token: its own, derived from it, so a Host can't read another's records,
    /// drive the CLI's routes, or prove itself as another Host. Derived rather than kept, so a dev that joined the checkout's
    /// collector makes its Hosts' from the run's token it read, and a Host its watch restarts keeps its own.
    /// </summary>
    internal static string HostCredential(string token, string launch, string project) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"levee-dev-host\n{launch}\n{project}")));

    internal const string EarlierTool = "This checkout's dotnet levee dev and this one are of different Levee tools: one hands each Host the run's token, "
        + "the other each its own credential, so their Hosts can't share a collector. Fix: stop the running dotnet levee dev (Ctrl+C in its terminal), "
        + "then start both with the same tool (dotnet tool restore).";

    /// <summary>A Host is handed a credential where dev runs it in Development: it's the one process that sends the collector anything.</summary>
    internal static bool Handed(DevRunnable runnable) => !runnable.Web && runnable.Development;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <param name="also">Routes beside <see cref="Features"/>': a test's, standing for a feature's.</param>
    /// <param name="queue">The queue the jobs routes read: a test's, standing for the checkout's.</param>
    public static async Task<DevCollector> StartAsync(string root, DevRun run, CancellationToken ct, int traces = 1000, int sends = 1000,
        IEnumerable<Action<IEndpointRouteBuilder, DevCollector>>? also = null, IDevQueue? queue = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = "levee-dev-collector",
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production",
        });
        // Nothing of the checkout's or the shell's: no Kestrel endpoint, URL or setting may add a listener beside the one here.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Configure(new ConfigurationBuilder().Build());
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
            o.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        var collector = new DevCollector(app, root, NewToken(), run, traces, sends, queue);
        app.UseRouting();
        app.Use(collector.GuardAsync);
        foreach (var map in Features.Concat(also ?? []))
        {
            map(app, collector);
        }
        await app.StartAsync(ct);
        collector.Port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        return collector;
    }

    /// <summary>The run's addresses as Kestrel holds them: one, on 127.0.0.1.</summary>
    internal IReadOnlyList<string> Addresses => [.. _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses];

    /// <summary>How a request proved it's the run's.</summary>
    internal enum Caller
    {
        None,
        Bearer,
        Cookie,
        Host,
    }

    /// <summary>Metadata on a route only a Host or the CLI may call (ingestion, minting a launch URL): a browser's cookie isn't enough.</summary>
    internal sealed class BearerOnly
    {
        public static readonly BearerOnly Instance = new();
    }

    /// <summary>Metadata on a route a Host calls with its own credential (its records, a sign-in's take); every other refuses one.</summary>
    internal sealed class HostRoute
    {
        public static readonly HostRoute Instance = new();
    }

    /// <summary>Metadata on the one route a nonce authenticates: the launch URL's redemption.</summary>
    internal sealed class ByNonce
    {
        public static readonly ByNonce Instance = new();
    }

    private async Task GuardAsync(HttpContext http, RequestDelegate next)
    {
        var response = http.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        // A launch URL's nonce, or anything else in a URL here, never leaves in a Referer.
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Frame-Options"] = "DENY";
        // Only the authority it's handed out as: a name another site rebinds to 127.0.0.1 is refused before anything is read.
        var browser = string.Equals(http.Request.Host.Value, $"{BrowserHost}:{Port.ToString(CultureInfo.InvariantCulture)}", StringComparison.OrdinalIgnoreCase);
        if (!browser && !string.Equals(http.Request.Host.Value, Url.Authority, StringComparison.Ordinal))
        {
            await Refuse(http, StatusCodes.Status421MisdirectedRequest, $"The collector answers only at {Url.Authority} and {BrowserHost}.");
            return;
        }
        var endpoint = http.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<ByNonce>() is not null)
        {
            await next(http);
            return;
        }
        var (caller, session) = Authenticate(http);
        if (caller == Caller.None)
        {
            await Refuse(http, StatusCodes.Status401Unauthorized,
                "The collector takes the run's token. Fix: dotnet levee dev trace (or inbox, ui) reads it from this checkout's dotnet levee dev; a browser opens dotnet levee dev ui's URL.");
            return;
        }
        if (caller == Caller.Cookie && endpoint?.Metadata.GetMetadata<BearerOnly>() is not null)
        {
            await Refuse(http, StatusCodes.Status403Forbidden, "This route takes the run's token as a bearer, never a browser's session.");
            return;
        }
        if (caller == Caller.Host && endpoint?.Metadata.GetMetadata<HostRoute>() is null)
        {
            await Refuse(http, StatusCodes.Status403Forbidden, "A Host's own credential reaches only what a Host sends the collector (its records, a sign-in's take); this route takes the run's token.");
            return;
        }
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !HttpMethods.IsOptions(http.Request.Method)
            && Mutation(http, caller, session) is { } refused)
        {
            await Refuse(http, StatusCodes.Status403Forbidden, refused);
            return;
        }
        http.Items[typeof(Caller)] = caller;
        if (session is not null)
        {
            http.Items[typeof(Session)] = session;
        }
        await next(http);
    }

    /// <summary>The browser's session: its cookie's value, and the antiforgery token a change it asks for carries.</summary>
    internal sealed record Session(string Id, string Antiforgery);

    private (Caller, Session?) Authenticate(HttpContext http)
    {
        var authorization = http.Request.Headers.Authorization.ToString();
        if (authorization.Length > 0)
        {
            // A request that names a bearer is judged by it alone, never by a cookie beside it.
            if (!authorization.StartsWith("Bearer ", StringComparison.Ordinal))
            {
                return (Caller.None, null);
            }
            var bearer = authorization["Bearer ".Length..];
            if (Same(bearer, _token))
            {
                return (Caller.Bearer, null);
            }
            if (HostHolding(bearer) is { } host)
            {
                http.Items[typeof(DevRunnable)] = host;
                return (Caller.Host, null);
            }
            return (Caller.None, null);
        }
        if (http.Request.Cookies.TryGetValue(Cookie, out var id) && id is not null && _sessions.TryGetValue(id, out var antiforgery))
        {
            return (Caller.Cookie, new Session(id, antiforgery));
        }
        return (Caller.None, null);
    }

    /// <summary>The Host whose credential <paramref name="bearer"/> is, of a live launch: one that left, or whose dev ended, takes its Hosts' with it.</summary>
    private DevRunnable? HostHolding(string bearer)
    {
        DevRunnable? held = null;
        foreach (var launch in Run.Launches())
        {
            foreach (var runnable in launch.Runnables.Where(Handed))
            {
                if (Same(bearer, Encoding.UTF8.GetBytes(HostCredential(Token, launch.Id, runnable.Project))))
                {
                    held = runnable;
                }
            }
        }
        return held;
    }

    private string? Mutation(HttpContext http, Caller caller, Session? session)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (caller is Caller.Bearer or Caller.Host)
        {
            return origin.Length == 0 || origin == BrowserOrigin || origin == Url.GetLeftPart(UriPartial.Authority) ? null
                : $"A change from {origin} is refused: the collector takes one from its own origin or the CLI's, which sends none.";
        }
        if (origin != BrowserOrigin)
        {
            return $"A change from {(origin.Length == 0 ? "no origin" : origin)} is refused: a browser's comes from {BrowserOrigin}.";
        }
        return session is not null && Same(http.Request.Headers[Antiforgery].ToString(), Encoding.UTF8.GetBytes(session.Antiforgery)) ? null
            : $"A change from the browser carries its session's {Antiforgery} header, as GET /session gives it.";
    }

    private static bool Same(string given, byte[] expected) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), expected);

    internal static Task Refuse(HttpContext http, int status, string message)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new { message }, DevJson.Served);
    }

    /// <summary>A one-time URL that opens a browser's session here: good once, for <see cref="LaunchLifetime"/>.</summary>
    internal string Launch()
    {
        var nonce = Base64Url(RandomNumberGenerator.GetBytes(32));
        _launches[nonce] = DateTimeOffset.UtcNow + LaunchLifetime;
        foreach (var (old, until) in _launches)
        {
            if (until < DateTimeOffset.UtcNow)
            {
                _launches.TryRemove(old, out _);
            }
        }
        return $"{BrowserOrigin}/launch/{nonce}";
    }

    /// <summary>Redeems a launch URL's nonce, once: a session, or null when it's spent, expired or never was.</summary>
    internal Session? Redeem(string nonce)
    {
        if (!_launches.TryRemove(nonce, out var until) || until < DateTimeOffset.UtcNow)
        {
            return null;
        }
        var session = new Session(Base64Url(RandomNumberGenerator.GetBytes(32)), Base64Url(RandomNumberGenerator.GetBytes(32)));
        _sessions[session.Id] = session.Antiforgery;
        return session;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (Queue is IAsyncDisposable queue)
        {
            await queue.DisposeAsync();
        }
    }
}

/// <summary>The collector's own routes: what the Hosts send, what's read back, and a browser's session.</summary>
internal static class DevCollectorRoutes
{
    public static void Map(IEndpointRouteBuilder routes, DevCollector collector)
    {
        routes.MapPost(DevShapes.TracesIngest, (Delegate)((HttpContext http) => IngestAsync(http, DevShapes.TraceBytes, (DevTrace t) => Valid(t), collector.Traces.Add)))
            .WithMetadata(DevCollector.BearerOnly.Instance, DevCollector.HostRoute.Instance);
        // A keyed delivery's id is its key's own, so a repeat from another Host, or one its Host forgot, is kept once.
        routes.MapPost(DevShapes.SendsIngest, (Delegate)((HttpContext http) => IngestAsync(http, DevShapes.SendBytes, (DevSend s) => Valid(s),
                (DevSend s) => collector.Sends.AddNew(s, kept => kept.Id == s.Id))))
            .WithMetadata(DevCollector.BearerOnly.Instance, DevCollector.HostRoute.Instance);

        routes.MapGet("/health", () => Results.Json(new { ok = true }, DevJson.Served));
        routes.MapGet("/run", () => Results.Json(new { root = collector.Run.Root, launches = collector.Run.Launches() }, DevJson.Served));
        routes.MapPost("/run/launches", async (HttpContext http) =>
        {
            var launch = await http.Request.ReadFromJsonAsync<DevLaunch>(DevJson.Served, http.RequestAborted);
            if (launch is null || launch.Runnables is null || !launch.Process.Alive())
            {
                return Results.Json(new { message = "A launch names its process, alive, and what it runs." }, DevJson.Served, statusCode: StatusCodes.Status400BadRequest);
            }
            // An earlier tool hands its Hosts the run's token, which reaches every route here: its launch joins no collector that gives each Host its own.
            if (!launch.OwnCredentials)
            {
                return Results.Json(new { message = DevCollector.EarlierTool }, DevJson.Served, statusCode: StatusCodes.Status409Conflict);
            }
            collector.Run.Add(launch);
            return Results.Json(new { id = launch.Id, ownCredentials = true }, DevJson.Served);
        }).WithMetadata(DevCollector.BearerOnly.Instance);
        routes.MapDelete("/run/launches/{id}", (string id) => collector.Run.Remove(id) ? Results.NoContent() : Results.NotFound())
            .WithMetadata(DevCollector.BearerOnly.Instance);

        // Filtered before the last are taken: --last 5 --operation x is x's last five, wherever they fall among the rest.
        routes.MapGet("/traces", (int? last, string? operation, string? status, string? linked) =>
            Statuses(status) is not { } statuses
                ? Results.Json(new { message = $"status takes ok, refused or failed, or several by commas: not {status}." }, DevJson.Served,
                    statusCode: StatusCodes.Status400BadRequest)
                : Results.Json(collector.Traces.Newest(Last(last, collector.Traces.Capacity), t =>
                    (operation is null || t.Operation == operation) && (statuses.Count == 0 || statuses.Contains(t.Outcome.Status))
                    && (linked is null || t.LinkedCallId == linked)), DevJson.Served));
        routes.MapGet("/traces/{callId}", (string callId) =>
            collector.Traces.Find(t => t.CallId == callId) is { } trace ? Results.Json(trace, DevJson.Served) : NotFound($"No call {callId} is in the collector's last {collector.Traces.Capacity}."));
        routes.MapGet("/sends", (int? last, string? to, string? channel) => !ChannelOf(channel, out var chosen)
            ? Results.Json(new { message = $"/sends?channel= is one of {string.Join(", ", Enum.GetNames<DevChannel>().Select(n => n.ToLowerInvariant()))}." }, DevJson.Served,
                statusCode: StatusCodes.Status400BadRequest)
            : Results.Json(collector.Sends.Newest(Last(last, collector.Sends.Capacity), s =>
                    (string.IsNullOrWhiteSpace(to) || s.To.Contains(to.Trim(), StringComparer.OrdinalIgnoreCase)) && (chosen is null || s.Channel == chosen))
                .Select(s => s.Listed()), DevJson.Served));
        routes.MapGet("/sends/{id}", (string id) =>
            collector.Sends.Find(s => s.Id == id) is { } send ? Results.Json(send.Listed(), DevJson.Served) : NotFound($"No send {id} is in the collector's last {collector.Sends.Capacity}."));
        // The one way to a code: asked for, by its recipient, newest sent first. Hosts push on their own, so the ring's order is
        // when each arrived, and an older code arriving late isn't the one to sign in with.
        routes.MapGet("/codes", (string? to) => string.IsNullOrWhiteSpace(to)
            ? Results.Json(new { message = "/codes takes the recipient whose codes it shows: /codes?to=<address>." }, DevJson.Served, statusCode: StatusCodes.Status400BadRequest)
            : Results.Json(collector.Sends.Newest(collector.Sends.Capacity, s => s.CodeBearing && s.To.Contains(to.Trim(), StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(s => s.At), DevJson.Served));
        routes.MapGet("/model", (string? host, string? format, string? view, CancellationToken ct) => DevModel.ServeAsync(collector, host, format, view, ct));

        routes.MapPost("/launch", () => Results.Json(new { url = collector.Launch() }, DevJson.Served)).WithMetadata(DevCollector.BearerOnly.Instance);
        routes.MapGet("/launch/{nonce}", (HttpContext http, string nonce) =>
        {
            // Redeemed only on the browser's own origin, so the cookie it sets is that origin's.
            if (!string.Equals(http.Request.Host.Host, collector.BrowserHost, StringComparison.OrdinalIgnoreCase) || collector.Redeem(nonce) is not { } session)
            {
                return NotFound("This launch URL is spent or expired. Fix: run dotnet levee dev ui again for a new one.");
            }
            http.Response.Cookies.Append(DevCollector.Cookie, session.Id, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true,
            });
            return Results.Redirect("/");
        }).WithMetadata(DevCollector.ByNonce.Instance);
        routes.MapGet("/session", (HttpContext http) => http.Items[typeof(DevCollector.Session)] is DevCollector.Session session
            ? Results.Json(new { antiforgery = session.Antiforgery, header = DevCollector.Antiforgery }, DevJson.Served)
            : Results.Json(new { message = "/session is a browser's: open dotnet levee dev ui's URL." }, DevJson.Served, statusCode: StatusCodes.Status403Forbidden));
    }

    private static bool ChannelOf(string? channel, out DevChannel? chosen)
    {
        chosen = null;
        if (string.IsNullOrWhiteSpace(channel))
        {
            return true;
        }
        if (Enum.GetNames<DevChannel>().FirstOrDefault(n => string.Equals(n, channel.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } name)
        {
            return false;
        }
        chosen = Enum.Parse<DevChannel>(name);
        return true;
    }

    private static int Last(int? last, int capacity) => Math.Clamp(last ?? 50, 1, capacity);

    /// <summary>The statuses a <c>status=</c> names, none for every one; null where it names one that isn't.</summary>
    internal static HashSet<DevStatus>? Statuses(string? status)
    {
        var statuses = new HashSet<DevStatus>();
        foreach (var each in (status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<DevStatus>(each, ignoreCase: true, out var named) || !Enum.IsDefined(named) || char.IsAsciiDigit(each[0]))
            {
                return null;
            }
            statuses.Add(named);
        }
        return statuses;
    }

    private static IResult NotFound(string message) => Results.Json(new { message }, DevJson.Served, statusCode: StatusCodes.Status404NotFound);

    /// <summary>
    /// Each record of a Host's batch, kept or dropped on its own: one past its cap, missing a member, or of another version
    /// is dropped, and the rest kept.
    /// </summary>
    private static async Task<IResult> IngestAsync<T>(HttpContext http, int cap, Func<T, bool> valid, Action<T> keep)
        where T : class
    {
        JsonDocument batch;
        try
        {
            batch = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Json(new { message = "A batch is a JSON array of records." }, DevJson.Served, statusCode: StatusCodes.Status400BadRequest);
        }
        using (batch)
        {
            if (batch.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Results.Json(new { message = "A batch is a JSON array of records." }, DevJson.Served, statusCode: StatusCodes.Status400BadRequest);
            }
            int kept = 0, dropped = 0;
            foreach (var element in batch.RootElement.EnumerateArray())
            {
                if (Read<T>(element, cap) is { } record && valid(record))
                {
                    keep(record);
                    kept++;
                }
                else
                {
                    dropped++;
                }
            }
            return Results.Json(new { kept, dropped }, DevJson.Served, statusCode: StatusCodes.Status202Accepted);
        }
    }

    internal static T? Read<T>(JsonElement element, int cap)
        where T : class
    {
        if (element.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(element.GetRawText()) > cap
            || !element.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != DevShapes.Version)
        {
            return null;
        }
        try
        {
            return element.Deserialize<T>(DevJson.Wire);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool Valid(DevTrace trace) =>
        trace.Steps.Count <= DevShapes.Steps && trace.Sql.Count <= DevShapes.Statements && trace.Enqueued.Count <= DevShapes.Enqueues
        && trace.CallId.Length > 0 && trace.Steps.All(s => (s.Name == DevStepName.Provider) == (s.Call is not null))
        && trace.Outcome.Thrown is not { Length: > DevShapes.TypeName };

    internal static bool Valid(DevSend send) => send.To.Count <= DevShapes.Recipients && send.Id.Length > 0 && send.CallId.Length > 0;
}

/// <summary>
/// The app's model (C3's ArchModel) as <c>GET /model</c> serves it: one running Host's, read from the build dev made, as
/// <c>dotnet levee diagram</c> reads it; JSON by default, or drawn here as Mermaid.
/// </summary>
internal static class DevModel
{
    private static readonly string[] Formats = ["json", "mermaid", "c4"];

    public static async Task<IResult> ServeAsync(DevCollector collector, string? host, string? format, string? view, CancellationToken ct)
    {
        format ??= "json";
        if (!Formats.Contains(format, StringComparer.Ordinal))
        {
            return Refused(StatusCodes.Status400BadRequest, $"There's no format {format}. Fix: ?format={string.Join(", ?format=", Formats)}.");
        }
        if (view is not null && format != "mermaid")
        {
            return Refused(StatusCodes.Status400BadRequest, $"?view= draws one view as Mermaid. Fix: ?format=mermaid&view={view}.");
        }
        if (view is not null && !ArchMermaid.Views.Contains(view, StringComparer.Ordinal))
        {
            return Refused(StatusCodes.Status400BadRequest, $"There's no view {view}. Fix: ?view={string.Join(", ?view=", ArchMermaid.Views)}.");
        }
        var hosts = collector.Run.Launches().SelectMany(l => l.Runnables).Where(r => !r.Web)
            .DistinctBy(r => Path.GetFullPath(r.Project, collector.Root)).OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
        var named = host is null ? hosts : Chosen(hosts, host);
        DevRunnable chosen;
        switch (named)
        {
            case [var one]:
                chosen = one;
                break;
            case [] when hosts.Count == 0:
                return Refused(StatusCodes.Status404NotFound, "No Host runs under the checkout's dotnet levee dev, and the model is a running Host's. Fix: dotnet levee dev, "
                    + "or draw it from its build: dotnet levee diagram --json.");
            case []:
                return Refused(StatusCodes.Status404NotFound, $"No Host {host} runs under the checkout's dotnet levee dev ({Listed(hosts)}). {Fix(hosts, hosts)}");
            default:
                return Refused(StatusCodes.Status400BadRequest, $"The model is one Host's, and {named.Count} run ({Listed(named)}). {Fix(hosts, named)}");
        }
        ArchModel model;
        try
        {
            // dev built the solution before it started the Hosts: the model is read from that build, never a build of its own.
            model = await ArchModelReader.ReadAsync(chosen.Project, collector.Root, noBuild: true, ct);
        }
        catch (CliException e)
        {
            return Refused(StatusCodes.Status409Conflict, e.Message);
        }
        return format switch
        {
            "mermaid" => Results.Text(ArchMermaid.Render(model, view ?? "modules"), "text/plain; charset=utf-8"),
            "c4" => Results.Text(ArchMermaid.C4(model), "text/plain; charset=utf-8"),
            _ => Results.Text(ArchModelJson.Serialize(model), "application/json; charset=utf-8"),
        };
    }

    /// <summary>
    /// The Hosts <paramref name="host"/> names: those whose assembly it is, as their builds name them, else (none being) those
    /// whose name in the run or whose project it is. An assembly's name is the one the model goes by, so another Host's
    /// project or name being the same never makes it ambiguous.
    /// </summary>
    private static List<DevRunnable> Chosen(IReadOnlyList<DevRunnable> hosts, string host) =>
        hosts.Where(h => string.Equals(AssemblyOf(h), host, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } built ? built
        : [.. hosts.Where(h => string.Equals(h.Name, host, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileNameWithoutExtension(h.Project), host, StringComparison.OrdinalIgnoreCase))];

    /// <summary>For each of <paramref name="named"/>, a <c>?host=</c> that chooses it alone among <paramref name="hosts"/>; said where none does.</summary>
    private static string Fix(IReadOnlyList<DevRunnable> hosts, IEnumerable<DevRunnable> named)
    {
        var chosen = named.Select(h => (h, By: new[] { AssemblyOf(h), h.Name, Path.GetFileNameWithoutExtension(h.Project) }
            .FirstOrDefault(key => Chosen(hosts, key) is [var only] && only == h))).ToList();
        var by = chosen.Where(c => c.By is not null).Select(c => $"?host={c.By}").ToList();
        var none = chosen.Where(c => c.By is null).Select(c => c.h.Name).ToList();
        return (by.Count > 0 ? $"Fix: {string.Join(", ", by)}." : "Fix: give each Host an assembly name of its own (AssemblyName).")
            + (none.Count > 0 && by.Count > 0 ? $" No ?host= chooses {string.Join(", ", none)} alone: give it an assembly name of its own." : "");
    }

    /// <summary>Its assembly's name, as its build evaluated it; its project's file name where it wasn't read, as the SDK names one by default.</summary>
    private static string AssemblyOf(DevRunnable runnable) => runnable.Assembly ?? Path.GetFileNameWithoutExtension(runnable.Project);

    private static string Listed(IEnumerable<DevRunnable> hosts) =>
        string.Join(", ", hosts.Select(h => AssemblyOf(h) == h.Name ? h.Name : $"{h.Name}, built as {AssemblyOf(h)}"));

    private static IResult Refused(int status, string message) => Results.Json(new { message }, DevJson.Served, statusCode: status);
}
