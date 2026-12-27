using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

internal static partial class Dev
{
    /// <summary>
    /// Where the checkout's collector listens, the run's token, and this run's launch: each Host run in Development is handed
    /// its own credential, derived from the token for its launch and project (<see cref="DevCollector.HostCredential"/>).
    /// </summary>
    internal sealed record Handoff(string Url, string Token, string Launch);

    /// <summary>
    /// Sets the collector's variables on a process dev starts where it's a Host run in Development, and removes them from
    /// every other (a web, the Tool, a Host in another environment), so none inherits a token from the shell that ran dev.
    /// </summary>
    /// <param name="names">The names of the variables it inherits, which <paramref name="inherited"/> reads: the process's, unless named.</param>
    internal static void Hand(ProcessStartInfo start, Runnable? runnable, Func<string, string?> inherited, Handoff? collector, IEnumerable<string>? names = null)
    {
        if (collector is not null && runnable is { Web: false } && EnvironmentOf(runnable, inherited, names).Development)
        {
            start.Environment[DevShapes.CollectorVariable] = collector.Url;
            start.Environment[DevShapes.TokenVariable] = DevCollector.HostCredential(collector.Token, collector.Launch, runnable.Project);
            return;
        }
        start.Environment.Remove(DevShapes.CollectorVariable);
        start.Environment.Remove(DevShapes.TokenVariable);
    }

    /// <summary>A launch profile that sets the collector's variables would hand a process a collector dev didn't: refused.</summary>
    internal static void NoProfileHandoff(IReadOnlyList<Runnable> chosen)
    {
        foreach (var runnable in chosen)
        {
            var set = DevDatabase.LaunchVariables(runnable.Project).Keys.Where(k => k is DevShapes.CollectorVariable or DevShapes.TokenVariable or DevShapes.PublicUrlVariable).ToList();
            if (set.Count > 0)
            {
                throw new CliException($"{runnable.Name}'s launchSettings.json sets {string.Join(" and ", set)}, which dotnet levee dev alone sets, for a Host it runs "
                    + "in Development, with this run's collector (and --public-url's). Fix: remove them from its environmentVariables.");
            }
            var chose = DevDatabase.LaunchVariables(runnable.Project).Keys.Where(k => k is DevProviders.Variable or DevProviders.RecordingsVariable).ToList();
            if (chose.Count > 0)
            {
                throw new CliException($"{runnable.Name}'s launchSettings.json sets {string.Join(" and ", chose)}, which dotnet levee dev alone sets, for a Host it runs "
                    + "in Development, from this run's --real, --off, --record and --scenario. Fix: remove them from its environmentVariables; choose per run with those flags, "
                    + "or for good on the provider, [Provider(\"<name>\", Dev = DevUses.<Way>)].");
            }
        }
    }

    /// <summary>
    /// Each web reached at its own name under localhost (<c>site.localhost</c>), with <c>--named-origins</c>: its cookies
    /// apart from every other web's and the app's other checkouts'. Webs alone, and over http alone (<see cref="DevPorts.Assigned.At"/>):
    /// a Host is reached from processes as well as browsers, and only a browser resolves a name under localhost.
    /// </summary>
    internal static IReadOnlyList<DevPorts.Assigned> Origins(IReadOnlyList<DevPorts.Assigned> ports, bool named) =>
    [
        .. ports.Select(p => p.At(named && p.Runnable.Web ? OriginName(p.Runnable) : DevPorts.Launched.Localhost)),
    ];

    private static string OriginName(Runnable web)
    {
        var name = web.Name.ToLowerInvariant();
        return DnsLabel().IsMatch(name) ? $"{name}.localhost"
            : throw new CliException($"--named-origins reaches each web at its name under localhost, and {web.Name} isn't a DNS label (letters, digits and inner hyphens). "
                + "Fix: rename the project, or run without --named-origins.");
    }

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex DnsLabel();

    /// <summary>What this run runs, as the collector lists it.</summary>
    internal static DevLaunch Launch(IReadOnlyList<Runnable> chosen, IReadOnlyList<DevPorts.Assigned> ports, Func<string, string?> inherited, string? jobsRole = null) =>
        new(DevShapes.NewId(), DevProcess.Current,
        [
            .. chosen.Select(r => new DevRunnable(r.Name, r.Project, r.Web, r.Listens, r.SignsIn, EnvironmentOf(r, inherited).Development,
                ports.FirstOrDefault(p => p.Runnable == r)?.Url, r.AssemblyName,
                // As the web will read it, from what dev starts it with: a file's value an environment variable overrides isn't it.
                r.Web ? DevDatabase.ClientId(r, inherited) : null)),
        ], jobsRole, OwnCredentials: true);

    /// <summary>The checkout's collector for this run: its own, or the one a dev already running in the checkout started.</summary>
    internal sealed class Collecting : IAsyncDisposable
    {
        private readonly DevCollector? _own;
        private readonly DevClient? _joined;
        private readonly string _root;
        private readonly string _launch;

        private Collecting(string root, Handoff handoff, string launch, DevCollector? own, DevClient? joined, string said)
        {
            _root = root;
            Handoff = handoff;
            _launch = launch;
            _own = own;
            _joined = joined;
            Said = said;
        }

        public Handoff Handoff { get; }

        /// <summary>The line dev says of it.</summary>
        public string Said { get; }

        public static async Task<Collecting> StartAsync(string root, DevLaunch launch, CancellationToken ct)
        {
            using var held = await DevDiscovery.LockAsync(root, ct);
            if (await DevDiscovery.LiveAsync(root, ct) is { } live)
            {
                var client = new DevClient(DevClient.Http(live, TimeSpan.FromSeconds(10)));
                var joined = await client.PostAsync("/run/launches", launch, ct);
                // An earlier tool's collector takes the launch but none of the credentials this one would hand its Hosts.
                if (!OwnCredentials(joined))
                {
                    await client.DeleteAsync($"/run/launches/{launch.Id}", ct);
                    client.Dispose();
                    throw new CliException(DevCollector.EarlierTool);
                }
                return new Collecting(root, new Handoff(live.Url, live.Token, launch.Id), launch.Id, null, client,
                    $"Collector: the one dotnet levee dev (pid {live.Owner.Pid}) runs for this checkout, at {live.Url}; this run's Hosts send it what they do, until it stops.");
            }
            var run = new DevRun(root);
            run.Add(launch);
            var collector = await DevCollector.StartAsync(root, run, ct);
            DevDiscovery.Publish(root, new DevCollectorFile(collector.Url.ToString(), collector.BrowserOrigin, collector.Token, DevProcess.Current));
            return new Collecting(root, new Handoff(collector.Url.ToString(), collector.Token, launch.Id), launch.Id, collector, null,
                $"Collector: {collector.Url} (each Host run in Development sends it what it does): dotnet levee dev trace, inbox and ui read it.");
        }

        private static bool OwnCredentials(string joined)
        {
            try
            {
                using var answer = JsonDocument.Parse(joined);
                return answer.RootElement.ValueKind == JsonValueKind.Object
                    && answer.RootElement.TryGetProperty("ownCredentials", out var own) && own.ValueKind == JsonValueKind.True;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_own is not null)
            {
                await DevDiscovery.RemoveAsync(_root, _own.Token, CancellationToken.None);
                await _own.DisposeAsync();
            }
            if (_joined is not null)
            {
                try
                {
                    await _joined.DeleteAsync($"/run/launches/{_launch}", CancellationToken.None);
                }
                catch (CliException)
                {
                    // The collector it joined stopped first: nothing lists this run any more.
                }
                _joined.Dispose();
            }
        }
    }

    /// <summary>A collector route's JSON, indented for a person.</summary>
    internal static string Indented(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement, IndentedJson);

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
}
