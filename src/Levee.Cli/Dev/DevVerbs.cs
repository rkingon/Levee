using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>dev's verbs that read the checkout's collector: each a client of the dev running in the checkout, never of a Host.</summary>
internal static partial class DevVerbs
{
    /// <summary>
    /// The calls the Hosts made, newest first (<c>--last</c>, <c>--operation</c>, <c>--refused</c> for every call that didn't end
    /// ok), or one call whole by its id, with the attempts of what it enqueued; <c>--json</c> as the collector serves them.
    /// </summary>
    public static async Task<int> TraceAsync(Args args, string directory, TextWriter output, CancellationToken ct, TimeZoneInfo? zone = null)
    {
        var named = args.Positionals(1);
        if (named.Count > 1)
        {
            throw new CliException($"dotnet levee dev trace takes one call's id at most, not {string.Join(" ", named)}.");
        }
        var json = args.Flag("json");
        using var client = DevClient.Open(directory);
        if (named is [var callId])
        {
            if (!IsCallId(callId))
            {
                throw new CliException($"{callId} isn't a call's id. Fix: copy one from dotnet levee dev trace: 32 lowercase hex digits.");
            }
            var one = await client.GetAsync($"/traces/{callId}", ct);
            var linked = await client.GetAsync($"/traces?last=1000&linked={callId}", ct);
            await output.WriteLineAsync(json
                ? Dev.Indented(one)
                : DevTraceText.One(Read<DevTrace>(one), Read<List<DevTrace>>(linked), zone ?? TimeZoneInfo.Local));
            return 0;
        }
        var query = $"/traces?last={Last(args)}";
        if (args.Option("operation") is { } operation)
        {
            query += $"&operation={Uri.EscapeDataString(operation)}";
        }
        if (args.Flag("refused"))
        {
            query += "&status=refused,failed";
        }
        var listed = await client.GetAsync(query, ct);
        await output.WriteLineAsync(json ? Dev.Indented(listed) : DevTraceText.List(Read<List<DevTrace>>(listed), zone ?? TimeZoneInfo.Local));
        return 0;
    }

    internal static bool IsCallId(string id) => id.Length == 32 && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, DevJson.Served) ?? throw new CliException("The collector answered nothing to read.");

    /// <summary>
    /// The captured deliveries, newest first; a code-bearing one listed without its subject or bodies, which only
    /// <c>--code --to</c> shows, through the collector's <c>/codes</c>.
    /// </summary>
    public static async Task<int> InboxAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        var to = args.Option("to");
        var code = args.Flag("code");
        if (code && string.IsNullOrWhiteSpace(to))
        {
            throw new CliException("--code shows the codes sent to one recipient, so it takes whose. Fix: dotnet levee dev inbox --code --to <your-address>.");
        }
        using var client = DevClient.Open(directory);
        var json = code
            ? await client.GetAsync($"/codes?to={Uri.EscapeDataString(to!)}", ct)
            : await client.GetAsync($"/sends?last={Last(args)}{Query("to", to)}{Query("channel", args.Option("channel"))}", ct);
        if (args.Flag("json"))
        {
            await output.WriteLineAsync(Dev.Indented(json));
            return 0;
        }
        var sends = JsonSerializer.Deserialize<List<DevSend>>(json, DevJson.Served) ?? [];
        if (sends.Count == 0)
        {
            await output.WriteLineAsync(code ? $"No code has been sent to {to} in the collector's last deliveries." : "No delivery captured yet.");
            return 0;
        }
        foreach (var send in code ? sends.Take(1) : sends)
        {
            await output.WriteLineAsync(code ? Code(send) : Line(send));
        }
        return 0;
    }

    /// <summary>One delivery a line: when, by what, to whom, and its subject, or where a code-bearing one's is read.</summary>
    internal static string Line(DevSend send)
    {
        var to = string.Join(", ", send.To);
        var what = send.CodeBearing ? $"(a code: dotnet levee dev inbox --code --to {(send.To.Count > 0 ? send.To[0] : "<your-address>")})"
            : send.Subject ?? First(send.Text ?? Unmarked(send.Html)) ?? "";
        return $"{send.At.ToLocalTime():HH:mm:ss}  {send.Channel.ToString().ToLowerInvariant(),-7}  {to}  {what}  [{send.Provider} {send.Action}, call {send.CallId}]";
    }

    /// <summary>The newest code-bearing delivery to the recipient, whole: its subject and its text (or its HTML's, unmarked).</summary>
    internal static string Code(DevSend send) =>
        string.Join(Environment.NewLine, new[]
        {
            $"{send.At.ToLocalTime():HH:mm:ss}  {send.Channel.ToString().ToLowerInvariant()}  {string.Join(", ", send.To)}  [{send.Provider} {send.Action}]",
            send.Subject,
            send.Text ?? Unmarked(send.Html),
        }.Where(l => !string.IsNullOrWhiteSpace(l)));

    /// <summary>How long a replay's answer is waited for: past the collector's own deadline on the Host, so its answer, whatever it says, comes first.</summary>
    internal static readonly TimeSpan ReplayWait = DevInbound.Deadline + TimeSpan.FromSeconds(15);

    /// <summary>Replays a vendor's webhook through a Host's route (<see cref="DevInbound"/>), the payload read from a file.</summary>
    public static async Task<int> InboundAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        var route = args.Positional(1, "the route the vendor posts to, its connection in it: dotnet levee dev inbound /webhooks/<your-vendor>/<your-connection> --file <your-payload.json>");
        var file = args.Required("file", "the payload to replay, as the vendor sends it");
        var path = Path.GetFullPath(file, directory);
        if (!File.Exists(path))
        {
            throw new CliException($"--file {file} isn't a file. Fix: --file <your-payload.json>, the body as the vendor sends it.");
        }
        var headers = args.Options("header").Select(Header).ToList();
        using var client = DevClient.Open(directory, ReplayWait);
        var json = await client.PostAsync("/inbound/replay",
            new DevInbound.Replay(args.Option("host"), route, Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct)), headers.Count > 0 ? headers : null), ct,
            lost: "No reply was received. The Host may have taken the delivery. "
                + "Fix: look for its call, dotnet levee dev trace, before replaying it again.");
        if (args.Flag("json"))
        {
            await output.WriteLineAsync(Dev.Indented(json));
        }
        var replayed = JsonSerializer.Deserialize<DevInbound.Replayed>(json, DevJson.Served)!;
        if (!args.Flag("json"))
        {
            await output.WriteLineAsync(replayed.Webhook is null
                ? $"{replayed.Host} {replayed.Route} answered {replayed.Status}: {replayed.Message ?? "not a webhook route there"}."
                : $"{replayed.Host} {replayed.Route} ({replayed.Webhook}, {(replayed.Signed == "fixture" ? "the fixture's headers" : $"signed as {replayed.Signed}")}) answered {replayed.Status}"
                    + (replayed.Message is { } message ? $": {message}" : replayed.Inbox == "declined" ? ", declined by its source's filter: nothing kept." : "."));
        }
        return replayed.Webhook is not null && replayed.Status is >= 200 and < 300 ? 0 : 1;
    }

    private static DevInbound.Header Header(string header) =>
        header.IndexOf(':', StringComparison.Ordinal) is var colon and > 0
            ? new DevInbound.Header(header[..colon].Trim(), header[(colon + 1)..].Trim())
            : throw new CliException($"--header {header} isn't a header. Fix: --header \"<Name>: <value>\", as the vendor signed it.");

    private static string Query(string name, string? value) => string.IsNullOrWhiteSpace(value) ? "" : $"&{name}={Uri.EscapeDataString(value.Trim())}";

    private static string? First(string? text) => text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    // A person reads the inbox in a terminal: an HTML body's text, its markup dropped, never rendered.
    private static string? Unmarked(string? html) =>
        html is null ? null : System.Net.WebUtility.HtmlDecode(Markup().Replace(html, " ")).Trim() is { Length: > 0 } text ? Spaces().Replace(text, " ") : null;

    [System.Text.RegularExpressions.GeneratedRegex("<[^>]*>")]
    private static partial System.Text.RegularExpressions.Regex Markup();

    [System.Text.RegularExpressions.GeneratedRegex("\\s+")]
    private static partial System.Text.RegularExpressions.Regex Spaces();

    /// <summary>A launch URL for a browser, opened where there's one to open it in (unless <c>--no-browser</c>), and said either way.</summary>
    /// <param name="open">Opens a URL in the system's browser.</param>
    public static async Task<int> UiAsync(Args args, string directory, TextWriter output, CancellationToken ct, Action<string, TextWriter>? open = null)
    {
        using var client = DevClient.Open(directory);
        var url = JsonDocument.Parse(await client.PostAsync("/launch", null, ct)).RootElement.GetProperty("url").GetString()!;
        if (args.Flag("no-browser"))
        {
            await output.WriteLineAsync($"Open {url} in your browser (good once, for a minute).");
            return 0;
        }
        await output.WriteLineAsync($"Opening {url} (good once, for a minute).");
        (open ?? Open)(url, output);
        return 0;
    }

    /// <summary>
    /// Arms the collector with who the next sign-in through a Host's dev provider is, then opens the web's sign-in: the
    /// person still chooses the scheme on the provider's sign-in page, and its dev page answers at once as the one armed.
    /// </summary>
    public static async Task<int> SignInAsync(Args args, string directory, TextWriter output, CancellationToken ct, Action<string, TextWriter>? open = null)
    {
        var who = args.Option("as") is { Length: > 0 } given ? given.Trim()
            : throw new CliException("dotnet levee dev signin needs who signs in. Fix: dotnet levee dev signin <your-web> --as <your-email-or-subject>.");
        using var client = DevClient.Open(directory);
        if (args.Option("challenge") is { } challenge)
        {
            return await ApproveAsync(client, args, challenge, who, output, ct);
        }
        var web = Web(JsonDocument.Parse(await client.GetAsync("/run", ct)).RootElement, args.Positionals(1) switch
        {
            [] => null,
            [var one] => one,
            var many => throw new CliException($"dotnet levee dev signin takes one web, and was given {string.Join(' ', many)}. Fix: dotnet levee dev signin <your-web> --as {who}."),
        });
        var path = args.Option("path") ?? "/sign-in";
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new CliException($"--path {path} isn't a path of the web's. Fix: --path /<your-sign-in-path>, as the web's o.Paths.SignIn names it.");
        }
        var bound = Bound(args.Option("client"), web.Client, web.Name, who);
        var armed = JsonDocument.Parse(await client.PostAsync(DevShapes.SignInArm,
            new DevSignInArm(who, args.Option("scheme"), args.Option("tenant"), bound), ct)).RootElement;
        var until = armed.GetProperty("expires").GetDateTimeOffset().ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
        var url = web.Url.TrimEnd('/') + path;
        var through = args.Option("scheme") is { } scheme ? $"with {scheme}"
            : args.Option("tenant") is { } tenant ? $"with a scheme of {tenant}'s" : "with any scheme";
        await output.WriteLineAsync($"The next sign-in {through} to {web.Name} ({bound}) signs in as {who}, without the dev provider's page, until {until}, once.");
        var browser = !args.Flag("no-browser");
        await output.WriteLineAsync($"{(browser ? "Opening" : "Open")} {web.Name}'s sign-in at {url}: choose the scheme there. A browser already signed in to {web.Name}, "
            + "or to its identity provider, goes straight back as whoever it is: sign out first.");
        if (browser)
        {
            (open ?? Open)(url, output);
        }
        return 0;
    }

    /// <summary>
    /// Approves the one sign-in whose dev provider's page shows <paramref name="challenge"/>: no web is needed, and nothing is
    /// opened, since that page is already open where the person signs in (a phone, through <c>dotnet levee dev --public-url</c>).
    /// </summary>
    private static async Task<int> ApproveAsync(DevClient client, Args args, string challenge, string who, TextWriter output, CancellationToken ct)
    {
        var code = DevSignInArm.Code(challenge);
        if (!DevSignInArm.IsCode(code))
        {
            throw new CliException($"--challenge {challenge} isn't a code the dev provider's page shows. Fix: the code as the page shows it, "
                + $"dotnet levee dev signin --challenge ABCD-EFGH --as {who}.");
        }
        if (args.Positionals(1).Count > 0)
        {
            throw new CliException($"dotnet levee dev signin --challenge approves a page already open, and takes no web. Fix: dotnet levee dev signin --challenge {challenge} --as {who}.");
        }
        var armed = JsonDocument.Parse(await client.PostAsync(DevShapes.SignInArm,
            new DevSignInArm(who, args.Option("scheme"), args.Option("tenant"), args.Option("client")) { Challenge = code }, ct)).RootElement;
        var until = armed.GetProperty("expires").GetDateTimeOffset().ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
        await output.WriteLineAsync($"The sign-in whose page shows {challenge} signs in as {who}, its page going on by itself, until {until}, once.");
        return 0;
    }

    /// <summary>The web named, as the run lists it (the only one, when none is named).</summary>
    internal static (string Name, string Url, string Project, string? Client) Web(JsonElement run, string? named)
    {
        var webs = run.GetProperty("launches").EnumerateArray().SelectMany(l => l.GetProperty("runnables").EnumerateArray())
            .Where(r => r.GetProperty("web").GetBoolean())
            .Select(r => (Name: r.GetProperty("name").GetString()!, Url: r.TryGetProperty("url", out var u) ? u.GetString() : null,
                Project: r.GetProperty("project").GetString()!, Client: r.TryGetProperty("client", out var c) ? c.GetString() : null))
            .DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var listed = webs.Count == 0 ? "none" : string.Join(", ", webs.Select(w => w.Name));
        var found = named is null
            ? webs.Count == 1 ? webs[0] : throw new CliException($"dotnet levee dev signin takes the web to sign in to, and dev runs {listed}. Fix: dotnet levee dev signin <your-web> --as <your-email-or-subject>.")
            : webs.FirstOrDefault(w => string.Equals(w.Name, named, StringComparison.OrdinalIgnoreCase)) is { Name: not null } match ? match
            : throw new CliException($"dotnet levee dev runs no web {named}: it runs {listed}. Fix: name one of those, or run dotnet levee dev with {named} in it.");
        return found.Url is { } url ? (found.Name, url, found.Project, found.Client)
            : throw new CliException($"{found.Name} isn't listening yet, so there's no sign-in to open. Fix: wait for dotnet levee dev to list where it is, then this again.");
    }

    /// <summary>
    /// The client an arm is held to, before anything is armed: <c>--client</c>, else the one the web runs as, as dev composed
    /// its configuration when it started it (<see cref="DevRunnable.Client"/>). An arm held to no client, or to one a file
    /// names that the web doesn't run as, would be taken by another web: where neither is known, nothing is armed.
    /// </summary>
    internal static string Bound(string? given, string? running, string web, string who) =>
        given ?? running
        ?? throw new CliException($"An arm is held to {web}'s client, and dev read none from how it started {web} (its Identity:ClientId comes from somewhere "
            + $"dev doesn't compose, or it names none), so nothing was armed. Fix: dotnet levee dev signin {web} --as {who} --client <your-web-client-id>.");

    /// <summary>
    /// The platform's own opener for <paramref name="url"/>, started as any process dev starts, without the shell's handoff: a
    /// shell-executed start can't have its environment changed, so it would hand the browser what the shell holds.
    /// </summary>
    internal static ProcessStartInfo Opener(string url) => Child.Unhanded(
        OperatingSystem.IsWindows() ? new ProcessStartInfo("rundll32", ["url.dll,FileProtocolHandler", url])
        : OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", [url])
        : new ProcessStartInfo("xdg-open", [url]));

    private static void Open(string url, TextWriter output)
    {
        try
        {
            Process.Start(Opener(url))?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            output.WriteLine("No browser opened it: open the URL above.");
        }
    }

    private static string Last(Args args) =>
        args.Option("last") is not { } last ? "50"
        : int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n.ToString(CultureInfo.InvariantCulture)
        : throw new CliException($"--last {last} isn't a count. Fix: --last 20.");
}
