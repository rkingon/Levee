using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Levee.Cli;

/// <summary>
/// A vendor's webhook replayed through a Host's own route: <c>POST /inbound/replay</c>, sent once to the one Development Host
/// it's for, at the URL dev gave it, on the connection the Host proved it holds its own credential on. Signed there for the
/// route's connection, or sent with the headers a fixture carries; either way the route, its root and its connection run as
/// a vendor's POST would.
/// </summary>
internal static partial class DevInbound
{
    internal sealed record Replay(string? Host, string Route, string Body, IReadOnlyList<Header>? Headers);

    internal sealed record Header(string Name, string Value);

    internal sealed record Replayed(string Host, string Route, int Status, string? Webhook, string? Signed, string? Message)
    {
        /// <summary>What the inbox made of it, as the Host said (<c>accepted</c>, <c>duplicate</c>, <c>declined</c>); null from a Host that doesn't say.</summary>
        public string? Inbox { get; init; }
    }

    private const int MaxHeaders = 32;

    private const int MaxMessage = 64 * 1024;

    private static readonly TimeSpan MessageWait = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    // What a fixture can't set: how the request is framed and addressed, and the replay's own mark.
    private static readonly HashSet<string> Framing = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Upgrade", "Expect", "Cookie", "Authorization", "Proxy-Authorization",
    };

    public static void Map(IEndpointRouteBuilder routes, DevCollector collector) =>
        routes.MapPost("/inbound/replay", async (HttpContext http) =>
        {
            Replay? replay;
            try
            {
                replay = await http.Request.ReadFromJsonAsync<Replay>(DevJson.Served, http.RequestAborted);
            }
            catch (JsonException)
            {
                replay = null;
            }
            if (replay is null)
            {
                return Refused(StatusCodes.Status400BadRequest, "A replay names its route and its body: {\"route\": \"/webhooks/<your-vendor>/<your-connection>\", \"body\": \"<base64>\"}.");
            }
            var (status, message, replayed) = await ReplayAsync(replay, collector.Run.Launches(), collector.Token, TimeProvider.System, http.RequestAborted);
            return replayed is not null ? Results.Json(replayed, DevJson.Served) : Refused(status, message!);
        });

    internal static async Task<(int Status, string? Message, Replayed? Replayed)> ReplayAsync(Replay replay, IReadOnlyList<DevLaunch> launches, string token,
        TimeProvider time, CancellationToken ct)
    {
        if (Unroutable(replay.Route) is { } route)
        {
            return (StatusCodes.Status400BadRequest, route, null);
        }
        byte[] body;
        try
        {
            body = Convert.FromBase64String(replay.Body ?? "");
        }
        catch (FormatException)
        {
            return (StatusCodes.Status400BadRequest, "A replay's body is base64.", null);
        }
        if (body.Length > DevReplay.MaxBody)
        {
            return (StatusCodes.Status413PayloadTooLarge, $"A replay's body is at most {DevReplay.MaxBody} bytes.", null);
        }
        var headers = replay.Headers ?? [];
        if (Unsendable(headers) is { } header)
        {
            return (StatusCodes.Status400BadRequest, header, null);
        }
        var hosts = launches.SelectMany(l => l.Runnables.Where(r => !r.Web && r.Listens && r.Development && r.Url is not null).Select(r => (Launch: l.Id, Host: r)))
            .GroupBy(r => r.Host.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        var named = replay.Host is { } wanted ? hosts.Where(h => string.Equals(h[0].Host.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList() : hosts;
        if (named.Count == 0)
        {
            return (StatusCodes.Status404NotFound, replay.Host is null
                ? "No Host dotnet levee dev runs in Development listens, so none has a webhook route to replay through. Fix: run the Host with dotnet levee dev."
                : $"{replay.Host} isn't a Host dotnet levee dev runs in Development that listens{Listed(hosts)}. Fix: --host {(hosts.Count > 0 ? hosts[0][0].Host.Name : "<your-host>")}.", null);
        }
        if (named.Count > 1)
        {
            return (StatusCodes.Status409Conflict, $"Several Hosts dotnet levee dev runs listen{Listed(hosts)}: a replay goes to one. Fix: --host {named[0][0].Host.Name}.", null);
        }
        // Each launch hands its Host its own credential: one name in two launches is two Hosts, and a replay proves one.
        if (named[0] is not [var (launch, host)])
        {
            return (StatusCodes.Status409Conflict, $"{named[0][0].Host.Name} runs under several dotnet levee devs of the checkout: a replay goes to one. Fix: stop the second dotnet levee dev.", null);
        }
        // The Host's own credential, never the run's: a listener holding another Host's can't prove itself this one.
        var key = DevCollector.HostCredential(token, launch, host.Project);
        if (!Uri.TryCreate(host.Url, UriKind.Absolute, out var at) || at.Scheme is not ("http" or "https") || !DevHostConnection.Loopback(at))
        {
            return (StatusCodes.Status400BadRequest, $"{host.Name} is listed at {host.Url}, which isn't on this machine's loopback: nothing is sent there.", null);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Deadline);
        var connection = new DevHostConnection();
        using var http = new HttpClient(connection.Handler(Deadline), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        string? unproven;
        try
        {
            unproven = await HelloAsync(http, at, key, host.Name, deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            unproven = $"{host.Name} didn't answer at {at}: nothing was sent.";
        }
        if (unproven is not null)
        {
            return (StatusCodes.Status502BadGateway, unproven, null);
        }
        var proven = connection.Written;
        var target = new Uri(at, replay.Route);
        var fixture = headers.Count > 0;
        using var request = DevHostConnection.Request(HttpMethod.Post, target);
        request.Content = new ByteArrayContent(body);
        foreach (var (name, value) in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(name, value))
            {
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
        if (request.Content.Headers.ContentType is null)
        {
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        if (fixture)
        {
            request.Headers.TryAddWithoutValidation(DevReplay.FixtureHeaders, string.Join(',', headers.Select(h => h.Name)));
        }
        request.Headers.TryAddWithoutValidation(DevReplay.Header,
            DevReplay.Mark(key, time.GetUtcNow(), DevReplay.Nonce(), at.Authority, target.PathAndQuery, fixture, body, headers.Select(h => KeyValuePair.Create(h.Name, h.Value))));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var webhook = Value(response, DevReplay.WebhookAnswer);
            return (StatusCodes.Status200OK, null, new Replayed(host.Name, replay.Route, (int)response.StatusCode, webhook, Value(response, DevReplay.SignedAnswer),
                webhook is null || (int)response.StatusCode >= 400 ? await MessageAsync(response, deadline.Token, ct) : null) { Inbox = Value(response, DevReplay.InboxAnswer) });
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var why = e is OperationCanceledException ? $"No answer came within {Deadline.TotalSeconds:0} seconds" : $"{host.Name}'s connection closed";
            // Once any of the replay's bytes left, the Host may have taken it: it's said so, and never sent again.
            return connection.Written == proven
                ? (StatusCodes.Status502BadGateway, $"{why} before the replay left, and no other connection is opened: nothing was sent. Fix: replay it again.", null)
                : (e is OperationCanceledException ? StatusCodes.Status504GatewayTimeout : StatusCodes.Status502BadGateway,
                    $"{why} before its answer: {host.Name} may have taken the delivery. Fix: look for its call, dotnet levee dev trace, before replaying it again.", null);
        }
    }

    private static async Task<string?> HelloAsync(HttpClient http, Uri at, string token, string name, CancellationToken ct)
    {
        var challenge = DevReplay.Nonce();
        HttpResponseMessage hello;
        try
        {
            // At the root, naming no route or connection until the listener proves it's the Host.
            using var asked = DevHostConnection.Request(new HttpMethod(DevReplay.HelloMethod), new Uri(at, $"/?c={challenge}"));
            hello = await http.SendAsync(asked, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return $"{name} isn't answering at {at}: nothing was sent. Fix: dotnet levee dev, with {name} up, then this again.";
        }
        using (hello)
        {
            if (hello.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                return $"{name} at {at} has no webhook route a replay reaches: nothing was sent. Fix: map the route on the app, builder.AddLeveeHost(o => o.Webhook<YourSource>(\"/webhooks/<your-vendor>/{{connection}}\")) and app.MapLeveeHost(), "
                    + "not only in a route group, and run the Host with dotnet levee dev in Development.";
            }
            string? proof = null;
            try
            {
                if (hello.IsSuccessStatusCode && await DevHostConnection.ReadAsync(hello.Content, DevHostConnection.MaxHello, ct) is (var body, false))
                {
                    proof = JsonDocument.Parse(body).RootElement.GetProperty("proof").GetString();
                }
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IOException or HttpRequestException)
            {
            }
            return DevReplay.Same(DevReplay.Hello(token, challenge, at.Authority), proof) ? null
                : $"What answers at {at} isn't {name} as this run started it (it doesn't hold the credential this run handed it): nothing was sent. Fix: restart dotnet levee dev.";
        }
    }

    private static string? Unroutable(string? route) =>
        route is null || route.Length is 0 or > 2048 || route[0] != '/' || route.StartsWith("//", StringComparison.Ordinal) || route.Contains('\\', StringComparison.Ordinal)
        || route.Contains('#', StringComparison.Ordinal) || route.Split('?')[0].Split('/').Any(s => s is ".." or ".") || route.Any(char.IsControl)
        || !Uri.TryCreate(route, UriKind.Relative, out _)
            ? $"A replay's route is the path the vendor posts to, on the Host: /webhooks/<your-vendor>/<your-connection>, not {(route is null ? "nothing" : $"'{route}'")}."
            : null;

    private static string? Unsendable(IReadOnlyList<Header> headers)
    {
        if (headers.Count > MaxHeaders)
        {
            return $"A fixture carries at most {MaxHeaders} headers.";
        }
        foreach (var header in headers)
        {
            if (header.Name is null || !Token().IsMatch(header.Name) || header.Value is null || header.Value.Any(c => c is '\r' or '\n' or '\0'))
            {
                return $"--header \"{header.Name}: ...\" isn't a header: \"<Name>: <value>\" on one line.";
            }
            if (Framing.Contains(header.Name) || header.Name.StartsWith("Levee-Dev-", StringComparison.OrdinalIgnoreCase))
            {
                return $"--header {header.Name} isn't a fixture's to set: the replay sets how it's sent. Fix: carry the headers the vendor signed, and leave {header.Name} out.";
            }
        }
        return null;
    }

    private static string Listed(List<List<(string Launch, DevRunnable Host)>> hosts) => hosts.Count == 0 ? "" : $" ({string.Join(", ", hosts.Select(h => h[0].Host.Name))})";

    private static string? Value(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values) ? string.Join(",", values) : null;

    /// <summary>
    /// The route's refusal, where it said one in JSON within <see cref="MaxMessage"/> bytes and <see cref="MessageWait"/>;
    /// anything else isn't read further. It's a courtesy beside the status already received, so a body that stalls, breaks
    /// or runs out the replay's deadline costs the message alone; only the caller's own <paramref name="ct"/> stops the replay.
    /// </summary>
    private static async Task<string?> MessageAsync(HttpResponseMessage response, CancellationToken deadline, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        wait.CancelAfter(MessageWait);
        try
        {
            var (body, truncated) = await DevHostConnection.ReadAsync(response.Content, MaxMessage, wait.Token);
            return !truncated && JsonDocument.Parse(body).RootElement is { ValueKind: JsonValueKind.Object } answer
                && answer.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private static IResult Refused(int status, string message) => Results.Json(new { message }, DevJson.Served, statusCode: status);

    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$")]
    private static partial Regex Token();
}
