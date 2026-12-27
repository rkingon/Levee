using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Levee.Web.Vite;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev</c>: every Host and web of the app under <c>dotnet watch</c>, after one build of the solution
/// less its tests and one install of the webs' packages, so no two hosts install the same workspace together; each
/// watch starts once the one before it has built, so no two start by building the projects they share together. Each
/// that listens does on the port <see cref="DevPorts"/> gives it, and each web is given the Host's URL as its
/// <see cref="PlatformSetting"/>; once all of them are up, it says where. Each web's host runs its own Vite on a port
/// it picks. Every line is prefixed with its project; Ctrl+C stops them all, each with everything it started.
/// </summary>
internal static partial class Dev
{
    public const string Command = "dev";

    /// <summary>A project dev runs: a Host, or a web (a Web project that's a process, not the shared library).</summary>
    /// <param name="Listens">It serves HTTP, so it's given a port and is up once it listens: a web, or a Host on
    /// Microsoft.NET.Sdk.Web whose <c>LeveeDevListens</c> isn't false.</param>
    /// <param name="SignsIn">A Host that signs people in with Levee.Identity, as <see cref="DevDatabase.SigningAsync"/> reads it:
    /// its stores connect as a role of their own, and a web's authority is its URL.</param>
    /// <param name="Drains">A Host composing Levee's events module, as <see cref="DevDatabase.SigningAsync"/> reads it: its drains
    /// connect as a role of their own.</param>
    /// <param name="UserSecretsId">The user secrets its build names, as <see cref="DevDatabase.EvaluatedAsync(IReadOnlyList{Runnable}, CancellationToken)"/> reads it; null where it names none.</param>
    /// <param name="AssemblyName">Its assembly's name as its build names it (its project's file name unless it says otherwise): a Host's alone; null where unread.</param>
    internal sealed record Runnable(string Name, string Project, bool Web, bool Listens = true, bool SignsIn = false, bool Drains = false,
        string? UserSecretsId = null, string? AssemblyName = null);

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        // Its real path, as check's: Razor names a component by its path from the project, and the two disagree through a link (macOS's /tmp and /var).
        var root = DevDatabase.Root(workingDirectory);
        var all = await DevDatabase.EvaluatedAsync(await DevDatabase.SigningAsync(Find(root), ct), ct);
        OneKeyPerName(all);
        var chosen = Choose(all, args.Positionals(0));
        NoProfileHandoff(chosen);
        var providers = Providers(args);
        var ports = Origins(DevPorts.Assign(chosen, DevPorts.Flags(args.Options("port"), all), DevPorts.Settings, DevPorts.Remembered(root), DevPorts.Free, DevPorts.Holder),
            args.Flag("named-origins"));
        DevPorts.Remember(root, ports, chosen);
        foreach (var chose in DevPorts.Chose(ports))
        {
            output.WriteLine(chose);
        }
        var issued = DevIssuers.Of(ports, args.Options("public-url"), Environment.GetEnvironmentVariable);
        foreach (var said in issued.Said)
        {
            output.WriteLine(said);
        }
        if (chosen.Any(r => r.Web) && NodeProblem(NodeVersion()) is { } problem)
        {
            throw new CliException(problem);
        }
        var installs = Installs(chosen, PackageManager.Runs);
        var app = DevDatabase.Read(root) with { Drains = all.Any(r => r.Drains) };
        var jobs = app.Jobs;
        var unset = args.Flag("no-database") ? new Dictionary<Runnable, IReadOnlyList<string>>()
            : DevDatabase.Unset(chosen, jobs, Environment.GetEnvironmentVariable, app.Drains);
        if (unset.Count > 0 && app.Tools.Count > 1)
        {
            throw new CliException(DevDatabase.SeveralTools(app.Tools));
        }
        if (DevDatabase.Split(chosen, [.. unset.Keys], Environment.GetEnvironmentVariable) is { } split)
        {
            throw new CliException(split);
        }
        // Every Host dev would give its database, not only those this run starts: a run of one makes what another would connect to.
        var given = DevDatabase.Unset(all, jobs, Environment.GetEnvironmentVariable, app.Drains).Keys;
        var roles = unset.Count == 0 ? null : DevDatabase.Named(given, jobs, Environment.GetEnvironmentVariable, app.Drains);
        var names = DevDatabase.For(root);
        DevDatabase.Started? database = null;
        string? legacy = null;
        if (unset.Count > 0 || args.Flag("reset-database"))
        {
            // Before the build, so a Docker that isn't running fails the run at once, and a container just made initializes meanwhile.
            var image = await DevDatabase.ImageAsync(given, ct);
            var remembered = DevPorts.Remembered(root).TryGetValue(names.Container, out var last) ? last : (int?)null;
            var docker = new DevDatabase.Cli();
            database = await DevDatabase.StartAsync(docker, names, image, args.Flag("reset-database"),
                refused => DevDatabase.Port(remembered, [.. DevPorts.Reserved(ports), .. refused], DevPorts.Free), ct);
            DevPorts.Remember(root, names.Container, database.Port);
            // Said when this checkout's is made, where a developer would look for the data the app-wide one held.
            legacy = database.Did.StartsWith("made", StringComparison.Ordinal) ? await DevDatabase.LegacyAsync(docker, names, ct) : null;
        }
        // Once the database has its port, which no URL may name.
        var reached = Urls(all, ports, DevPorts.Remembered(root), DevPorts.RememberedUrls(root), DevPorts.Settings);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var signals = Signals(stop, output);
        foreach (var (directory, command) in installs)
        {
            output.WriteLine($"{string.Join(' ', command)} (in {Path.GetRelativePath(root, directory)})");
            var installed = await Child.RunAsync(Start(command, directory), Child.Build, stop.Token, line => Say(output, line), line => Say(error, line));
            if (installed.Code != 0)
            {
                error.WriteLine($"{string.Join(' ', command)} in {directory} failed (exit {installed.Code}): what it said is above. "
                    + "Fix: correct it, then run dotnet levee dev again; the lockfile is what's installed, so commit the one it writes.");
                return installed.Code;
            }
        }
        var solution = Files.Solution(root);
        if (!args.Flag("no-build"))
        {
            // A line per project as it's built: a first build with no build server takes minutes, and silence reads as a hang.
            var filter = await BuildFilterAsync(root, solution, Environment.GetEnvironmentVariable, stop.Token);
            output.WriteLine($"dotnet build {Path.GetRelativePath(root, filter)} ({Path.GetFileName(solution)} without its tests, which dotnet test builds; "
                + "a project at a time; the first build takes a few minutes)");
            var built = await Child.RunAsync(Child.Dotnet(BuildArguments(filter), root), Child.Build, stop.Token,
                line => Say(output, line), line => Say(error, line));
            if (built.Code != 0)
            {
                error.WriteLine($"The build failed (exit {built.Code}): what it said is above. Fix: correct it, then run dotnet levee dev again.");
                return built.Code;
            }
        }
        // As built: what a Host declares is what its compiled assemblies say, never its source's text.
        await HoldToDeclaredAsync(providers, chosen, Environment.GetEnvironmentVariable, stop.Token);
        var connections = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        string? jobsRole = null;
        if (database is not null && roles is not null)
        {
            var owner = DevDatabase.Connection(names, database.Port);
            // Read from the build, its Composition's included: what every Host given the database composes, as provisioning is for all of them.
            app = app with { Modules = await DevModules.ReadAsync(given.Where(r => !r.Web).Select(r => r.Project), stop.Token) };
            var provisioned = await DevDatabase.ProvisionAsync(app, roles, new DevDatabase.Npgsql(owner), owner, root,
                async (start, said, token) => await Child.RunAsync(start, Child.Build, token, said, said) is var ran ? (ran.Code, ran.Said) : default, stop.Token,
                app.Tool is { } tool ? line => Say(output, $"{Short(app.Name, tool)} | {line}") : null, reached);
            output.WriteLine(DevDatabase.Said(names, database, provisioned, [.. unset.Keys], roles, app.Tool));
            jobsRole = roles.Jobs;
            if (legacy is not null)
            {
                output.WriteLine($"  {legacy}");
            }
            foreach (var (host, settings) in unset)
            {
                connections[host.Project] = DevDatabase.Variables(settings, roles, names, database.Port);
                if (DevDatabase.Others(host, Environment.GetEnvironmentVariable, app.Drains) is { Count: > 0 } others)
                {
                    output.WriteLine($"  {host.Name}'s {string.Join(" and ", others.Select(o => $"Postgres:Logins:{o}"))} {(others.Count == 1 ? "is" : "are")} unset, and dev "
                        + "makes only the roles of the app, its jobs, sign-in and drains. Fix: set each login's Username and Password to the role it names, in the Host's "
                        + "appsettings.Development.json or its user secrets.");
                }
            }
        }
        else if (database is not null)
        {
            output.WriteLine($"Postgres: {names.Container} {database.Did}, and left empty: every Host dev runs names a server of its own.");
            if (legacy is not null)
            {
                output.WriteLine($"  {legacy}");
            }
        }
        await using var collecting = await Collecting.StartAsync(root, Launch(chosen, ports, Environment.GetEnvironmentVariable, jobsRole), stop.Token);
        output.WriteLine(collecting.Said);
        foreach (var said in NoPlatform(chosen, ports, r => PlatformSet(r, Environment.GetEnvironmentVariable)))
        {
            output.WriteLine(said);
        }
        output.WriteLine($"Running {string.Join(", ", chosen.Select(r => r.Name))} under dotnet watch; Ctrl+C stops them all.");
        return await RunAllAsync([.. Commands(chosen, ports, root, Environment.GetEnvironmentVariable, connections, reached, collecting.Handoff, providers, issued)
                .Select(c => (c.Runnable.Name, c.Start, c.Runnable.Listens))],
            output, stop.Token, () => Say(output, Listening(chosen, ports)));
    }

    /// <summary>The solution's build, or a filter of it, at minimal verbosity.</summary>
    internal static string[] BuildArguments(string solution) => ["build", solution, "-nologo", "-v:m", .. Child.NoBuildServers];

    internal static string BuildFilterFile(string root) => Path.Combine(root, ".levee", "dev-build.slnf");

    /// <summary>
    /// What dev builds: the solution less its tests, each other entry as the solution spells it. The app's PipelineTest
    /// project is held to every outcome the catalog declares (LEVEE127): built here, it would keep a Host from starting, and
    /// saying what it refuses as it starts, until every test is written. <c>dotnet test</c> and a build of the solution hold
    /// the tests as they always did. A test is one whose project file says so, unconditioned, and only that (one whose role
    /// is imported, conditioned, or said along with another is built), and that MSBuild evaluates as one still, after
    /// everything it imports, under the configuration and platform the solution's build gives it, as that build does: one a
    /// later import makes another role, that can't be evaluated, or whose configuration there can't be read, is built.
    /// </summary>
    /// <param name="names">The names of the variables <paramref name="environment"/> reads: the process's, unless named.</param>
    internal static Task<string> BuildFilterAsync(string root, string solution, Func<string, string?> environment, CancellationToken ct,
        IEnumerable<string>? names = null) =>
        BuildFilterAsync(root, solution, environment, EvaluatedTestAsync, Environment.ProcessorCount, ct, names);

    /// <param name="evaluate">Whether MSBuild evaluates the project as a test under the configuration given.</param>
    /// <param name="parallel">How many projects are evaluated at once: each evaluation is a <c>dotnet msbuild</c> of its own.</param>
    internal static async Task<string> BuildFilterAsync(string root, string solution, Func<string, string?> environment,
        Func<string, string, ProjectConfiguration, CancellationToken, Task<bool>> evaluate, int parallel, CancellationToken ct, IEnumerable<string>? names = null)
    {
        var filter = BuildFilterFile(root);
        var directory = Path.GetDirectoryName(filter)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ".gitignore"), "# dotnet levee dev's own: never committed.\n*\n");
        var entries = Files.SolutionEntries(solution);
        var configured = SolutionConfigured(solution, environment, names);
        using var evaluating = new SemaphoreSlim(parallel);
        var tests = (await Task.WhenAll(entries.Select(e => e.Path).Distinct(StringComparer.Ordinal).Where(Test).Select(async p =>
            {
                if (configured(p) is not { } configuration)
                {
                    return (Project: p, Test: false);
                }
                await evaluating.WaitAsync(ct);
                try
                {
                    return (Project: p, Test: await evaluate(p, solution, configuration, ct));
                }
                finally
                {
                    evaluating.Release();
                }
            })))
            .Where(p => p.Test).Select(p => p.Project).ToHashSet(StringComparer.Ordinal);
        var projects = entries.Where(e => !tests.Contains(e.Path)).Select(e => e.Listed).Distinct(StringComparer.Ordinal);
        // Written whole, then moved over the last: a second dev of the checkout may be building from it.
        var temporary = Path.Combine(directory, $"dev-build.{Environment.ProcessId}.tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(new { solution = new { path = Path.GetRelativePath(directory, solution), projects } }, FilterJson) + "\n");
        File.Move(temporary, filter, overwrite: true);
        return filter;
    }

    private static bool Test(string project)
    {
        try
        {
            var roles = XDocument.Load(project).Descendants().Where(e => e.Name.LocalName == "LeveeRole").ToList();
            // Each in a PropertyGroup of the project itself, neither conditioned: one in a Choose or a Target may not apply.
            return roles.Count > 0 && roles.All(r => r.Attribute("Condition") is null && r.Parent is { Name.LocalName: "PropertyGroup" } group
                && group.Attribute("Condition") is null && group.Parent?.Parent is null && TestRoles.Includes(r.Value.Trim()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the project's <c>LeveeRole</c>, as MSBuild evaluates it under the properties the solution's build gives each
    /// project, its configuration and platform among them, is a test's: a Directory.Build.targets, an import or a targets
    /// path it names may set it after its own file, conditioned on either. The solution's whole configuration
    /// (<c>CurrentSolutionConfigurationContents</c>) is MSBuild's to write, so it's evaluated both without it and with the
    /// project's own line of it: a role that changes with it is built.
    /// </summary>
    private static async Task<bool> EvaluatedTestAsync(string project, string solution, ProjectConfiguration configuration, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(solution)!;
        string[] properties =
        [
            "BuildingSolutionFile=true", $"SolutionDir={Escaped($"{dir}{Path.DirectorySeparatorChar}")}", $"SolutionPath={Escaped(solution)}",
            $"SolutionName={Escaped(Path.GetFileNameWithoutExtension(solution))}", $"SolutionFileName={Escaped(Path.GetFileName(solution))}",
            $"SolutionExt={Path.GetExtension(solution)}",
            .. configuration is { Configuration: { } c, Platform: { } p } ? [$"Configuration={Escaped(c)}", $"Platform={Escaped(p)}"] : Array.Empty<string>(),
        ];
        var contents = configuration is { Configuration: { } named, Platform: { } platform }
            ? $"<SolutionConfiguration><ProjectConfiguration AbsolutePath=\"{project}\" BuildProjectInSolution=\"True\">{named}|{platform}</ProjectConfiguration></SolutionConfiguration>"
            : "<SolutionConfiguration />";
        return await EvaluatedTestAsync(project, properties, ct)
            && await EvaluatedTestAsync(project, [.. properties, $"CurrentSolutionConfigurationContents={Escaped(contents).Replace("\"", "%22", StringComparison.Ordinal)}"], ct);
    }

    private static async Task<bool> EvaluatedTestAsync(string project, string[] properties, CancellationToken ct)
    {
        try
        {
            // Two properties, so the answer is JSON, apart from anything else MSBuild writes.
            var ran = await Child.RunAsync(Child.Dotnet(["msbuild", project, .. Child.NoNodeReuse, "-getProperty:LeveeRole", "-getProperty:MSBuildProjectFile", "-nologo",
                .. properties.Select(p => $"-p:{p}")]), Child.Evaluate, ct);
            var answer = ran.Output.IndexOf('{', StringComparison.Ordinal);
            if (ran.Code != 0 || answer < 0)
            {
                return false;
            }
            using var json = JsonDocument.Parse(ran.Output[answer..]);
            return json.RootElement.TryGetProperty("Properties", out var evaluated) && evaluated.TryGetProperty("LeveeRole", out var role)
                && TestRoles.Includes(role.GetString()?.Trim() ?? "");
        }
        catch (Exception e) when (e is CliException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The configuration and platform the solution's build gives a project. One the solution doesn't build (it maps none
    /// to the solution's configuration, or the solution has none) is given neither: whether dev leaves it out changes nothing.
    /// </summary>
    internal sealed record ProjectConfiguration(string? Configuration, string? Platform)
    {
        internal static readonly ProjectConfiguration Unbuilt = new(null, null);
    }

    /// <summary>
    /// The <see cref="ProjectConfiguration"/> the solution's build gives each project, by its full path, or null where it
    /// can't be read. The solution's configuration is the one the environment's <c>Configuration</c> and <c>Platform</c>
    /// name, as MSBuild reads them, or else MSBuild's default; a .sln maps each project to one of its own. A .slnx's
    /// mappings are MSBuild's to derive, so one is read only where nothing is mapped: a project with a mapping of its own,
    /// or a platform but Any CPU, is unknown.
    /// </summary>
    /// <param name="names">The names of the variables <paramref name="environment"/> reads: the process's, unless named.</param>
    internal static Func<string, ProjectConfiguration?> SolutionConfigured(string solution, Func<string, string?> environment, IEnumerable<string>? names = null)
    {
        var known = (names ?? InheritedNames()).ToList();
        // A global property from the environment in any spelling of its name, as MSBuild reads one; spellings that disagree
        // leave which one MSBuild reads unknown.
        string[] Given(string property) => [.. known.Append(property).Distinct(StringComparer.Ordinal)
            .Where(k => string.Equals(k, property, StringComparison.OrdinalIgnoreCase)).Select(environment).OfType<string>()
            .Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (Given("Configuration") is { Length: > 1 } || Given("Platform") is { Length: > 1 })
        {
            return _ => null;
        }
        var configuration = Given("Configuration").SingleOrDefault();
        var platform = Given("Platform").SingleOrDefault();
        try
        {
            var dir = Path.GetDirectoryName(solution)!;
            string Full(string path) => Path.GetFullPath(Path.Combine(dir, path.Replace('\\', Path.DirectorySeparatorChar)));
            var text = File.ReadAllText(solution);
            if (solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                var document = XDocument.Parse(text);
                var declared = document.Root?.Element("Configurations");
                var types = declared?.Elements("BuildType").Select(t => (string?)t.Attribute("Name")).OfType<string>().ToList() ?? [];
                var platforms = declared?.Elements("Platform").Select(t => (string?)t.Attribute("Name")).OfType<string>().ToList() ?? [];
                var type = configuration ?? (types.Count == 0 || types.Contains("Debug", StringComparer.OrdinalIgnoreCase) ? "Debug" : null);
                var anyCpu = platforms.All(n => n.Equals(AnyCpu, StringComparison.OrdinalIgnoreCase)) && (platform is null || platform.Equals(AnyCpu, StringComparison.OrdinalIgnoreCase));
                var unmapped = document.Descendants("Project").Where(e => !e.Elements().Any(m => m.Name.LocalName is "BuildType" or "Platform" or "Build"))
                    .Select(e => (string?)e.Attribute("Path")).OfType<string>().Select(Full).ToHashSet(StringComparer.Ordinal);
                return project => type is not null && anyCpu && unmapped.Contains(project) ? new(type, "AnyCPU") : null;
            }
            var ids = SlnProjectId().Matches(text).GroupBy(m => Full(m.Groups["path"].Value), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Groups["id"].Value, StringComparer.Ordinal);
            var section = text.IndexOf("GlobalSection(SolutionConfigurationPlatforms)", StringComparison.Ordinal);
            var solutions = section < 0 ? []
                : SlnConfiguration().Matches(text[section..text.IndexOf("EndGlobalSection", section, StringComparison.Ordinal)])
                    .Select(m => (Configuration: m.Groups["configuration"].Value.Trim(), Platform: m.Groups["platform"].Value.Trim())).ToList();
            if (solutions.Count == 0)
            {
                return _ => ProjectConfiguration.Unbuilt;
            }
            // As MSBuild's SolutionFile defaults: Debug, else the first; Any CPU, else Mixed Platforms, else the first.
            var chosenConfiguration = configuration ?? solutions.Select(s => s.Configuration).FirstOrDefault(n => n.Equals("Debug", StringComparison.OrdinalIgnoreCase))
                ?? solutions[0].Configuration;
            var chosenPlatform = platform ?? solutions.Select(s => s.Platform).FirstOrDefault(n => n.Equals(AnyCpu, StringComparison.OrdinalIgnoreCase))
                ?? solutions.Select(s => s.Platform).FirstOrDefault(n => n.Equals("Mixed Platforms", StringComparison.OrdinalIgnoreCase)) ?? solutions[0].Platform;
            var chosen = $"{chosenConfiguration}|{chosenPlatform}";
            if (!solutions.Any(s => $"{s.Configuration}|{s.Platform}".Equals(chosen, StringComparison.OrdinalIgnoreCase)))
            {
                return _ => null;
            }
            var active = SlnActiveConfiguration().Matches(text).Where(m => m.Groups["solution"].Value.Trim().Equals(chosen, StringComparison.OrdinalIgnoreCase))
                .GroupBy(m => m.Groups["id"].Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new ProjectConfiguration(g.Last().Groups["configuration"].Value.Trim(),
                    g.Last().Groups["platform"].Value.Trim() is var named && named.Equals(AnyCpu, StringComparison.OrdinalIgnoreCase) ? "AnyCPU" : named), StringComparer.OrdinalIgnoreCase);
            return project => !ids.TryGetValue(project, out var id) ? null : active.GetValueOrDefault(id, ProjectConfiguration.Unbuilt);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return _ => null;
        }
    }

    private const string AnyCpu = "Any CPU";

    [GeneratedRegex(@"^Project\(""[^""]*""\)\s*=\s*""[^""]*"",\s*""(?<path>[^""]+)"",\s*""(?<id>\{[^""]+\})""", RegexOptions.Multiline)]
    private static partial Regex SlnProjectId();

    [GeneratedRegex("""^\s*(?<configuration>[^|=\r\n]+)\|(?<platform>[^=\r\n]+?)\s*=""", RegexOptions.Multiline)]
    private static partial Regex SlnConfiguration();

    [GeneratedRegex("""^\s*(?<id>\{[^}\r\n]+\})\.(?<solution>[^=\r\n]+?)\.ActiveCfg\s*=\s*(?<configuration>[^|\r\n]+)\|(?<platform>[^\r\n]+?)\s*$""", RegexOptions.Multiline)]
    private static partial Regex SlnActiveConfiguration();

    /// <summary>A property's value as a <c>-p:</c> switch takes it: a <c>;</c> or <c>,</c> in a path would split it.</summary>
    private static string Escaped(string value) =>
        value.Replace("%", "%25", StringComparison.Ordinal).Replace(";", "%3B", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);

    private static readonly JsonSerializerOptions FilterJson = new() { WriteIndented = true };

    internal const string AspNetCoreEnvironment = "ASPNETCORE_ENVIRONMENT";

    internal const string DotnetEnvironment = "DOTNET_ENVIRONMENT";

    internal const string Development = "Development";

    /// <summary>The environments a process may run in under dev, one for each value set for it, and the variable dev sets, where it sets one.</summary>
    internal sealed record Environments(IReadOnlyList<string> Names, string? Variable = null, string? Value = null)
    {
        /// <summary>Only when every value set says so: values that disagree fail safe.</summary>
        public bool Development => Names.All(n => string.Equals(n, Dev.Development, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The one environment the process runs in, spelled as it's given: a variable's launch profile value over the one
        /// inherited. Null for one that listens given both variables, differing, which wins being the host's, not dev's.
        /// </summary>
        public string? Effective { get; init; }
    }

    /// <summary>
    /// A process's environment, from what it inherits and what its launch profile says, neither taken over the other: which
    /// wins isn't dev's to decide. One that listens reads either variable; where neither is set, dev sets
    /// <c>ASPNETCORE_ENVIRONMENT=Development</c>. A Host that doesn't listen is a generic host, which reads
    /// <c>DOTNET_ENVIRONMENT</c> alone; where that's unset, dev sets it, to the <c>ASPNETCORE_ENVIRONMENT</c> given, else
    /// Development. Each variable is read in any spelling of its name, as the host's configuration reads it
    /// (<c>DOTNET_environment</c>), each spelling's value one more it may run in.
    /// </summary>
    /// <param name="names">The names of the variables it inherits, which <paramref name="inherited"/> reads: the process's, unless named.</param>
    internal static Environments EnvironmentOf(Runnable runnable, Func<string, string?> inherited, IEnumerable<string>? names = null)
    {
        var known = (names ?? InheritedNames()).ToList();
        // Its own spelling first: of values that differ only in case, dev reads its settings file by the first.
        static IEnumerable<string> Spellings(IEnumerable<string> keys, string variable) =>
            keys.Where(k => string.Equals(k, variable, StringComparison.OrdinalIgnoreCase)).OrderBy(k => k != variable);
        string[] Inherited(string variable) => [.. Spellings(known.Append(variable), variable).Distinct(StringComparer.Ordinal).Select(inherited).OfType<string>()];
        var written = DevDatabase.LaunchVariables(runnable.Project);
        // What dev sets, from the profile as written: the launch profile's first, as dotnet watch sets it over what the Host
        // inherits; of two that differ only in case, its spelling is the one the Host reads its environment's settings file by.
        string[] Given(string variable) =>
            [.. Spellings(written.Keys, variable).Select(k => written[k]).Concat(Inherited(variable)).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        var dotnet = Given(DotnetEnvironment);
        var aspNetCore = Given(AspNetCoreEnvironment);
        var (variable, value) = runnable.Listens
            ? dotnet.Length + aspNetCore.Length == 0 ? (AspNetCoreEnvironment, Development) : default
            : dotnet.Length > 0 ? default
            : aspNetCore.Length == 0 ? (DotnetEnvironment, Development)
            // Left unset where the values given disagree, a generic host runs as Production.
            : aspNetCore.Length == 1 ? (DotnetEnvironment, aspNetCore[0]) : default((string?, string?));
        // What the process is handed: the profile's value as dotnet watch expands it, empty too (an environment named nothing),
        // over what dev sets, over what it inherits. A value inherited under the profile's is one too, neither taken over the other.
        var profile = DevDatabase.LaunchVariables(runnable.Project, inherited);
        // The profile replaces only the spellings it names: another inherited stays beside it, either the one read.
        string[] Handed(string named) => Spellings(profile.Keys, named).ToArray() is { Length: > 0 } keys
            ? [.. keys.Select(k => profile[k]), .. Spellings(known.Append(named), named).Distinct(StringComparer.Ordinal).Except(keys, StringComparer.Ordinal).Select(inherited).OfType<string>()]
            : variable == named ? [value!] : Inherited(named);
        string[] Beneath(string named) => variable != named ? [.. Inherited(named).Where(v => v.Length > 0)] : [];
        if (runnable.Listens)
        {
            string[] handed = [.. Handed(DotnetEnvironment), .. Handed(AspNetCoreEnvironment)];
            // An empty one is an environment too, whatever the other names: which of the two wins is the host builder's, so a
            // process handed one is never taken as running in Development.
            return new([.. handed.Concat(Beneath(DotnetEnvironment)).Concat(Beneath(AspNetCoreEnvironment)).Distinct(StringComparer.OrdinalIgnoreCase)], variable, value)
            {
                Effective = handed.Distinct(StringComparer.Ordinal).ToList() is [var one] ? one : null,
            };
        }
        var runs = Handed(DotnetEnvironment) is { Length: > 0 } given ? given : ["Production"];
        return new([.. runs.Concat(Beneath(DotnetEnvironment)).Distinct(StringComparer.OrdinalIgnoreCase)], variable, value)
        {
            Effective = runs.Distinct(StringComparer.Ordinal).ToList() is [var only] ? only : null,
        };
    }

    /// <summary>The names of the variables this process has, which each it starts inherits.</summary>
    internal static IEnumerable<string> InheritedNames() => Environment.GetEnvironmentVariables().Keys.Cast<string>();

    /// <summary>
    /// What dev sets for a process beside what it inherits. Each is a property of every build its watch runs too, so none is
    /// named as one MSBuild or the SDK reads.
    /// </summary>
    /// <param name="names">The names of the variables it inherits, which <paramref name="inherited"/> reads: the process's, unless named.</param>
    internal static Dictionary<string, string> Variables(Runnable runnable, Func<string, string?> inherited, IEnumerable<string>? names = null)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1",
            // Its "Now listening on:" (or, from a Host that doesn't listen, "Application started.") is how dev knows each is
            // up, and when the next watch may start: an app's settings that quiet it would hold the rest. Not a property
            // name, for its dots.
            [LifetimeVariable] = "Information",
        };
        if (EnvironmentOf(runnable, inherited, names) is { Variable: { } variable, Value: { } value })
        {
            variables[variable] = value;
        }
        return variables;
    }

    /// <summary>
    /// Each process's <c>dotnet watch</c>: one that listens on its port (<c>--urls</c>, over what its launch profile says), each
    /// web given the Host's URL as its <see cref="PlatformSetting"/> when dev runs one Host that listens (and as its
    /// <see cref="AuthorityVariable"/> where that Host references Levee.Identity), and each Host every
    /// web's and listening Host's URL (<see cref="Urls"/>).
    /// </summary>
    /// <param name="ports">Each listening process's port.</param>
    /// <param name="each">What a process is given beside its <see cref="Variables"/>, by its project: a Host's connection strings to the database dev provisioned.</param>
    /// <param name="collector">The checkout's collector, handed to each Host run in Development (<see cref="Hand"/>).</param>
    /// <param name="providers">The run's choices for its providers, handed with the checkout's recordings to each Host run in Development (<see cref="HandProviders"/>).</param>
    /// <param name="issued">Each Host's issuer as dev serves it, and its public URL, handed with its collector (<see cref="DevIssuers"/>).</param>
    internal static IReadOnlyList<(Runnable Runnable, ProcessStartInfo Start)> Commands(IReadOnlyList<Runnable> chosen, IReadOnlyList<DevPorts.Assigned> ports,
        string root, Func<string, string?> inherited, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? each = null,
        IReadOnlyDictionary<string, string>? urls = null, Handoff? collector = null, DevProviders? providers = null, DevIssuers.Issued? issued = null)
    {
        var hosts = ports.Where(p => !p.Runnable.Web).ToList();
        return
        [
            .. chosen.Select(r =>
            {
                var set = Variables(r, inherited);
                if (r.Web && hosts.Count == 1)
                {
                    set[PlatformVariable] = hosts[0].Url;
                    // Its issuer where dev knows it, else the URL it's reached at, which a provider with no issuer of its own names.
                    if (hosts[0].Runnable.SignsIn)
                    {
                        set[AuthorityVariable] = issued?.Issuers.GetValueOrDefault(hosts[0].Runnable.Project) ?? hosts[0].Url;
                    }
                }
                if (!r.Web)
                {
                    foreach (var (name, url) in urls ?? new Dictionary<string, string>())
                    {
                        set[name] = url;
                    }
                    if (issued?.Set.GetValueOrDefault(r.Project) is { } issuer)
                    {
                        set[DevIssuers.IssuerVariable] = issuer;
                    }
                }
                foreach (var (name, value) in each?.GetValueOrDefault(r.Project) ?? new Dictionary<string, string>())
                {
                    set[name] = value;
                }
                List<string> watch = ["watch", "--project", r.Project, "--non-interactive"];
                if (ports.FirstOrDefault(p => p.Runnable == r) is { } port)
                {
                    watch.AddRange(["--", "--urls", string.Join(';', port.Binds)]);
                }
                var start = Child.Dotnet(watch, root, set);
                Hand(start, r, inherited, collector);
                // Beside the collector alone: the dev provider it widens is composed only where the collector is handed.
                if (start.Environment.ContainsKey(DevShapes.CollectorVariable) && issued?.Public.GetValueOrDefault(r.Project) is { } served)
                {
                    start.Environment[DevShapes.PublicUrlVariable] = served;
                }
                else
                {
                    start.Environment.Remove(DevShapes.PublicUrlVariable);
                }
                HandProviders(start, r, inherited, providers ?? DevProviders.None, Recordings(root));
                return (r, start);
            }),
        ];
    }

    /// <summary>
    /// Why a web is given no <see cref="PlatformSetting"/> beside several Hosts that listen, where its own settings set none
    /// (<paramref name="set"/>): which Host's catalog it calls isn't dev's to choose.
    /// </summary>
    internal static IEnumerable<string> NoPlatform(IReadOnlyList<Runnable> chosen, IReadOnlyList<DevPorts.Assigned> ports, Func<Runnable, bool> set)
    {
        var hosts = ports.Where(p => !p.Runnable.Web).ToList();
        if (hosts.Count < 2)
        {
            yield break;
        }
        foreach (var web in chosen.Where(r => r.Web && !set(r)))
        {
            yield return $"{web.Name} is given no {PlatformSetting}: dev runs {hosts.Count} Hosts that listen ({string.Join(", ", hosts.Select(h => $"{h.Runnable.Name} at {h.Url}"))}), "
                + $"and which one's catalog a web calls isn't dev's to choose; a web generate web wrote refuses to start without it. Fix: set {PlatformSetting} in "
                + $"{web.Name}'s settings for the environment it runs in (appsettings.Development.json) to that Host's URL, its port pinned by the Host's "
                + $"launchSettings.json's applicationUrl; or run the web with that Host alone: dotnet levee dev {web.Name} {hosts[0].Runnable.Name}.";
        }
    }

    /// <summary>
    /// Whether a web's own configuration sets <see cref="PlatformSetting"/>, read in the one environment it runs in; false where
    /// that can't be said, so dev says why it gave none.
    /// </summary>
    internal static bool PlatformSet(Runnable web, Func<string, string?> environment) =>
        EnvironmentOf(web, environment).Effective is { } effective
        && DevDatabase.HostSettings.Set(DevDatabase.HostSettings.Of(web, environment, environments: [effective]), PlatformSetting) is not null;

    /// <summary>The level of the log that says an app is up, as the variable dev sets: over any the app's settings give it.</summary>
    internal const string LifetimeVariable = "Logging__LogLevel__Microsoft.Hosting.Lifetime";

    /// <summary>The setting a web reads its Host's URL from, as generate web writes it: in Levee's section, so no one else's.</summary>
    internal const string PlatformSetting = "Levee:Platform";

    /// <summary>
    /// <see cref="PlatformSetting"/> as the environment variable dev sets. Every variable a build runs with is an MSBuild
    /// property too: a bare <c>Platform</c> is MSBuild's CPU platform, and a web given it built for a CPU named by a URL.
    /// </summary>
    internal const string PlatformVariable = "Levee__Platform";

    /// <summary>
    /// The setting a web's <c>AddLeveeSignIn</c> reads its identity provider from, as the variable dev sets: the Host's URL,
    /// where the Host signs people in with Levee.Identity.
    /// </summary>
    internal const string AuthorityVariable = "Identity__Authority";

    /// <summary>The section a Host and the Tool read each web's URL from, by the web's name as dev lists it: <c>Levee:Webs:Site</c>.</summary>
    internal const string WebsSection = "Levee:Webs";

    /// <summary>A web's URL as the environment variable dev sets: in Levee's section, as <see cref="PlatformVariable"/> is.</summary>
    internal static string WebVariable(string web) => $"Levee__Webs__{web}";

    /// <summary>The section a Host and the Tool read each listening Host's URL from, by the Host's name as dev lists it: <c>Levee:Hosts:Api</c>.</summary>
    internal const string HostsSection = "Levee:Hosts";

    /// <summary>A Host's URL as the environment variable dev sets.</summary>
    internal static string HostVariable(string host) => $"Levee__Hosts__{host}";

    /// <summary>
    /// Refuses a project that listens whose name isn't its own: one with <c>__</c>, which a variable's name splits into
    /// sections, or two alike ignoring case, as configuration's keys do; a Host and a web alike have keys of their own, but
    /// dev runs each by that name, which can't tell them apart.
    /// </summary>
    internal static void OneKeyPerName(IReadOnlyList<Runnable> all)
    {
        var listening = all.Where(r => r.Listens).ToList();
        if (listening.FirstOrDefault(r => r.Name.Contains("__", StringComparison.Ordinal)) is { } split)
        {
            var (variable, section) = split.Web ? (WebVariable(split.Name), WebsSection) : (HostVariable(split.Name), HostsSection);
            throw new CliException($"{Path.GetFileNameWithoutExtension(split.Project)} is {split.Name} to dev, which gives each Host {(split.Web ? "a web's" : "a Host's")} URL "
                + $"by that name as the variable {variable}, and a variable's __ splits it into sections ({section}:{split.Name.Replace("__", ":", StringComparison.Ordinal)}). "
                + "Fix: rename the project without __.");
        }
        if (listening.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
        {
            var both = string.Join(" and ", same.Select(r => Path.GetFileNameWithoutExtension(r.Project)));
            var web = same.First().Web;
            throw new CliException(same.Any(r => r.Web != web)
                ? $"{both} are both {same.Key} to dev, which runs each by that name (dotnet levee dev {same.Key}, --port {same.Key}=), so one would be taken for the other. "
                    + "Fix: rename one of the projects."
                : $"{both} are both {same.Key} to dev, which gives each Host {(web ? "a web's" : "a Host's")} URL by that name "
                    + $"({(web ? WebsSection : HostsSection)}:{same.Key}), so one would be lost. Fix: rename one of the projects.");
        }
    }

    /// <summary>
    /// Each of the app's webs' and listening Hosts' URLs, by its variable: where it's reached this run; for one dev doesn't
    /// run, the URL dev last gave it (where a dev still running it listens), else the first its launchSettings.json pins,
    /// unless dev has given that port to anything else (a process of this run, another project, the database). None for
    /// one with neither, or a Host that doesn't listen.
    /// </summary>
    /// <param name="remembered">Each port dev last gave, by what it gave it to (<see cref="DevPorts.Remembered"/>).</param>
    /// <param name="urls">Each URL dev last gave a project (<see cref="DevPorts.RememberedUrls"/>), its scheme and the ports beside its one.</param>
    internal static IReadOnlyDictionary<string, string> Urls(IReadOnlyList<Runnable> all, IReadOnlyList<DevPorts.Assigned> ports,
        IReadOnlyDictionary<string, int> remembered, IReadOnlyDictionary<string, IReadOnlyList<DevPorts.Launched>> urls, Func<string, IReadOnlyList<DevPorts.Launched>?> settings)
    {
        var held = DevPorts.Reserved(ports);
        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var each in all.Where(r => r.Listens))
        {
            var variable = each.Web ? WebVariable(each.Name) : HostVariable(each.Name);
            if (ports.FirstOrDefault(p => p.Runnable == each) is { } assigned)
            {
                given[variable] = assigned.Url;
                continue;
            }
            var key = Path.GetFileNameWithoutExtension(each.Project);
            var at = urls.GetValueOrDefault(key) is [var last, ..] ? last : settings(each.Project)?.FirstOrDefault(l => l.Port != 0);
            if (at is not null && !held.Contains(at.Port) && !remembered.Any(r => r.Key != key && r.Value == at.Port)
                && !urls.Any(u => u.Key != key && u.Value.Any(l => l.Port == at.Port)))
            {
                given[variable] = at.Url;
            }
        }
        return given;
    }

    /// <summary>Where each process listens, once they're all up: the list a developer opens them from.</summary>
    internal static string Listening(IReadOnlyList<Runnable> chosen, IReadOnlyList<DevPorts.Assigned> ports)
    {
        var width = chosen.Max(r => r.Name.Length);
        return "Listening (Ctrl+C stops them all):" + string.Concat(chosen.Select(r => $"\n  {r.Name.PadRight(width)}  " + (ports.FirstOrDefault(p => p.Runnable == r) is { } p
            ? $"{string.Join(", ", p.Urls)}{(p.Moved is { } moved ? $"  (moved: {moved.ToString(CultureInfo.InvariantCulture)}, its port last time, was taken)" : "")}"
            : "running (no HTTP)")));
    }

    /// <summary>
    /// The app's Hosts and webs, by their <c>LeveeRole</c>, among the projects its solution lists; a Web project is a web when
    /// it's a process (Sdk.Web). A Host listens on Sdk.Web unless its <c>LeveeDevListens</c> says it doesn't: which host its
    /// code builds, dev doesn't guess.
    /// </summary>
    internal static IReadOnlyList<Runnable> Find(string root)
    {
        var app = Path.GetFileNameWithoutExtension(Files.Solution(root));
        string Short(string project) => Dev.Short(app, project);
        return
        [
            .. Files.ProjectsOf(root, "Host").Select(p => (Project: p, Text: File.ReadAllText(p)))
                .Select(p => new Runnable(Short(p.Project), p.Project, Web: false, Listens: WebSdk(p.Text) && !DoesntListen().IsMatch(p.Text))),
            .. Files.ProjectsOf(root, "Web").Where(p => WebSdk(File.ReadAllText(p))).Select(p => new Runnable(Short(p), p, Web: true)),
        ];
    }

    /// <summary>A project's name without the app's (Host, Site, Tool), as each line it writes is prefixed.</summary>
    internal static string Short(string app, string project)
    {
        var name = Path.GetFileNameWithoutExtension(project);
        return name.StartsWith(app + ".", StringComparison.Ordinal) ? name[(app.Length + 1)..] : name;
    }

    private static bool WebSdk(string project) => project.Contains("Sdk=\"Microsoft.NET.Sdk.Web\"", StringComparison.Ordinal);

    [GeneratedRegex(@"<LeveeDevListens>\s*false\s*</LeveeDevListens>", RegexOptions.IgnoreCase)]
    private static partial Regex DoesntListen();

    /// <summary>The ones named (by their name with or without the app's), or all of them.</summary>
    internal static IReadOnlyList<Runnable> Choose(IReadOnlyList<Runnable> all, IReadOnlyList<string> named)
    {
        if (all.Count == 0)
        {
            throw new CliException("The app has no Host or web to run (<LeveeRole>Host</LeveeRole>, or <LeveeRole>Web</LeveeRole> on Microsoft.NET.Sdk.Web). "
                + "Fix: run it in a Levee app, or add a web: dotnet levee generate web Site.");
        }
        if (named.Count == 0)
        {
            return all;
        }
        var chosen = new List<Runnable>();
        foreach (var name in named)
        {
            var found = all.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(r.Project), name, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"{name} isn't one of the app's Hosts or webs ({string.Join(", ", all.Select(r => r.Name))}). Fix: name one of them, or none to run them all.");
            if (!chosen.Contains(found))
            {
                chosen.Add(found);
            }
        }
        return chosen;
    }

    /// <summary>
    /// The installs the chosen webs need, one per workspace (an app's webs share one, at its root) where a web has no
    /// Vite installed yet: its directory, and the lockfile's manager's command.
    /// </summary>
    internal static IReadOnlyList<(string Directory, IReadOnlyList<string> Command)> Installs(IReadOnlyList<Runnable> chosen, Func<string, bool> runs) =>
    [
        .. chosen.Where(r => r.Web)
            .Select(r => Path.Combine(Path.GetDirectoryName(r.Project)!, "ui"))
            .Where(ui => File.Exists(Path.Combine(ui, "package.json")))
            .Select(ui => (Ui: ui, Manager: PackageManager.Of(ui)))
            .Where(web => web.Manager.Vite(web.Ui) is null)
            .Select(web => web.Manager)
            .DistinctBy(m => m.Root, StringComparer.Ordinal)
            .Select(m => (m.Root, (IReadOnlyList<string>)[.. m.Command(runs) ?? throw new CliException(PnpmMissing(m)), .. PackageManager.Install])),
    ];

    internal static string PnpmMissing(PackageManager manager) =>
        $"dotnet levee dev installs the webs' packages with pnpm ({manager.Lockfile}, at {manager.Root}), and neither pnpm nor corepack, which "
        + "provides it, is on the PATH. Fix: run corepack enable (corepack ships with Node.js 22 and 24; npm install -g corepack adds it to a "
        + "later one), or install pnpm 10 (npm install -g pnpm@10).";

    internal static ProcessStartInfo Start(IReadOnlyList<string> command, string directory)
    {
        var start = Child.Unhanded(OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", ["/c", .. command]) : new ProcessStartInfo(command[0], command.Skip(1)));
        start.WorkingDirectory = directory;
        foreach (var (key, value) in PackageManager.Variables)
        {
            start.Environment[key] = value;
        }
        return start;
    }

    /// <summary>Why the webs' Vite can't run on the Node.js <paramref name="version"/> says (<c>node --version</c>'s answer, null when there's none), or null.</summary>
    internal static string? NodeProblem(string? version)
    {
        if (version is null)
        {
            return "dotnet levee dev runs each web's Vite, which needs Node.js, and node isn't on the PATH. "
                + "Fix: install Node.js 22 LTS (https://nodejs.org); Vite needs Node.js 20.19 or 22.12 and later.";
        }
        var parsed = Version.TryParse(version.Trim().TrimStart('v'), out var v) ? v : null;
        var supported = parsed is not null && parsed.Major switch
        {
            20 => parsed >= new Version(20, 19),
            22 => parsed >= new Version(22, 12),
            > 22 => true,
            _ => false,
        };
        return supported ? null
            : $"dotnet levee dev runs each web's Vite, and Node.js {version.Trim()} is older than Vite runs on. Fix: install Node.js 22 LTS (https://nodejs.org); Vite needs Node.js 20.19 or 22.12 and later.";
    }

    internal static string? NodeVersion()
    {
        try
        {
            using var node = Process.Start(Child.Unhanded(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false }))!;
            var answer = node.StandardOutput.ReadToEnd();
            return node.WaitForExit(TimeSpan.FromSeconds(30)) && node.ExitCode == 0 ? answer : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>How many of a process's last lines a report of its failure repeats together, where the others' don't interleave.</summary>
    internal const int Recent = 20;

    /// <summary>
    /// Runs each process until it ends or <paramref name="ct"/> stops them all, each line it writes prefixed with its name,
    /// and calls <paramref name="listening"/> once every one is up: one that listens once it has, one that doesn't once its
    /// host has started. Each starts once the one before it has built (its watch started the app or said its build failed,
    /// the app is up, or it ended): a watch builds everything its project references before it starts the app, and two
    /// started together build what they share at once, one failing on a file the other holds. A failure before a process is
    /// up is reported at once with its last lines: the app under a watch exiting before it was up, or its build failing,
    /// leaves the rest running, since the watch starts it again on the save that fixes it; a watch itself ending before its
    /// app was up stops them all, since nothing would start it again. One that ends after it was up is said, and the rest go
    /// on. Stopped, every process is killed with everything it started.
    /// </summary>
    internal static async Task<int> RunAllAsync(IReadOnlyList<(string Name, ProcessStartInfo Start, bool Listens)> processes, TextWriter output, CancellationToken ct,
        Action? listening = null)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var width = processes.Max(p => p.Name.Length);
        var ready = new HashSet<string>(StringComparer.Ordinal);
        var up = processes.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int? ended = null;
        var codes = await Task.WhenAll(processes.Select(async (p, i) =>
        {
            var prefix = $"{p.Name.PadRight(width)} | ";
            var recent = new Queue<string>();
            // A generic host never logs a URL; its console lifetime says when it has started.
            var upLine = p.Listens ? "Now listening on:" : "Application started.";
            bool Ready()
            {
                lock (ready)
                {
                    return ready.Contains(p.Name);
                }
            }
            string[] Last()
            {
                lock (recent)
                {
                    return [.. recent];
                }
            }
            void Line(string line)
            {
                Say(output, prefix + line);
                // An exception's frames would push its message out of the lines a report repeats.
                if (!StackFrame(line))
                {
                    lock (recent)
                    {
                        recent.Enqueue(line);
                        if (recent.Count > Recent)
                        {
                            recent.Dequeue();
                        }
                    }
                }
                if (line.Contains(upLine, StringComparison.Ordinal))
                {
                    bool all;
                    lock (ready)
                    {
                        all = ready.Add(p.Name) && ready.Count == processes.Count;
                    }
                    if (all)
                    {
                        listening?.Invoke();
                    }
                    up[i].TrySetResult();
                }
                else if (!stopping.IsCancellationRequested && Watched(line) is { } failure)
                {
                    if (failure.Build || !Ready())
                    {
                        Say(output, Report(p.Name, failure, Last(), p.Listens));
                    }
                    up[i].TrySetResult();
                }
                else if (Launched(line))
                {
                    up[i].TrySetResult();
                }
            }
            try
            {
                if (i > 0)
                {
                    await up[i - 1].Task.WaitAsync(stopping.Token);
                }
                var ran = await Child.RunAsync(p.Start, Timeout.InfiniteTimeSpan, stopping.Token, Line, Line);
                if (stopping.IsCancellationRequested)
                {
                    return 0;
                }
                if (Ready())
                {
                    Say(output, $"{prefix}exited ({ran.Code})");
                    return ran.Code;
                }
                lock (ready)
                {
                    ended ??= ran.Code == 0 ? 1 : ran.Code;
                }
                Say(output, Ended(p.Name, ran.Code, Last(), p.Listens));
                await stopping.CancelAsync();
                return ran.Code;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return 0;
            }
            finally
            {
                up[i].TrySetResult();
            }
        }));
        return ct.IsCancellationRequested ? 0 : ended ?? codes.FirstOrDefault(c => c != 0);
    }

    /// <summary>
    /// Whether a line is <c>dotnet watch</c> saying it built and started the app, and waits for a change: what it does to the
    /// projects is done. An app that doesn't log that it listens (its <c>Microsoft.Hosting.Lifetime</c> quieted) still says it.
    /// </summary>
    internal static bool Launched(string line) => line.StartsWith("dotnet watch", StringComparison.Ordinal) && line.EndsWith("Waiting for changes", StringComparison.Ordinal);

    /// <summary>What a watch said of the app it runs: its build failed, or the app exited, with its code when the watch knew it.</summary>
    internal sealed record Failure(bool Build, int? Code);

    /// <summary>
    /// The failure a line of <c>dotnet watch</c> reports, or null. A hot reload's compile errors aren't one: the app runs on,
    /// and the watch writes the errors after the line saying so.
    /// </summary>
    internal static Failure? Watched(string line)
    {
        if (!line.StartsWith("dotnet watch", StringComparison.Ordinal))
        {
            return null;
        }
        if (line.Contains("Fix the error to continue", StringComparison.Ordinal))
        {
            return new(Build: true, null);
        }
        var exited = WatchExited().Match(line);
        return !exited.Success ? null
            : new(Build: false, exited.Groups["code"].Success ? int.Parse(exited.Groups["code"].Value, CultureInfo.InvariantCulture)
                : exited.Groups["unknown"].Success ? null : 0);
    }

    [GeneratedRegex(@"\bExited(?: with error code (?<code>-?\d+)|(?<unknown> with unknown error code))?\s*$")]
    private static partial Regex WatchExited();

    private static bool StackFrame(string line)
    {
        var trimmed = line.TrimStart();
        return line.Length > trimmed.Length && (trimmed.StartsWith("at ", StringComparison.Ordinal) || trimmed.StartsWith("--- End of", StringComparison.Ordinal));
    }

    internal static string Report(string name, Failure failure, IReadOnlyList<string> last, bool listens) =>
        (failure.Build ? $"{name}'s build failed under dotnet watch." : $"{name} exited ({Code(failure.Code)}) before it {Up(listens)}.")
        + " Its last lines:" + Lines(last)
        + $"\n  Fix: correct what they say and save: dotnet watch builds and starts {name} again, and the rest go on running.";

    internal static string Ended(string name, int code, IReadOnlyList<string> last, bool listens) =>
        $"{name}'s dotnet watch ended ({Code(code)}) before {name} {Up(listens)}, so dev stops the rest. Its last lines:" + Lines(last)
        + "\n  Fix: correct what they say, then run dotnet levee dev again.";

    private static string Up(bool listens) => listens ? "listened" : "started";

    // A runtime that can't start exits with an HRESULT, which is looked up in hex.
    private static string Code(int? code) => code switch
    {
        null => "its exit code unknown",
        < 0 => $"exit {code.Value.ToString(CultureInfo.InvariantCulture)}, 0x{code.Value.ToString("X8", CultureInfo.InvariantCulture)}",
        _ => $"exit {code.Value.ToString(CultureInfo.InvariantCulture)}",
    };

    private static string Lines(IReadOnlyList<string> last) => last.Count == 0 ? " (none)" : string.Concat(last.Select(l => $"\n    {l}"));

    /// <summary>Ctrl+C (and a terminal closing, or a kill) stops the processes rather than this alone, so none is left running.</summary>
    internal static IDisposable Signals(CancellationTokenSource stop, TextWriter output)
    {
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            if (!stop.IsCancellationRequested)
            {
                Say(output, "Stopping...");
                stop.Cancel();
            }
        }
        List<PosixSignalRegistration> registered = [PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop), PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop)];
        if (!OperatingSystem.IsWindows())
        {
            registered.Add(PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop));
        }
        return new Registrations(registered);
    }

    private sealed class Registrations(List<PosixSignalRegistration> registrations) : IDisposable
    {
        public void Dispose() => registrations.ForEach(r => r.Dispose());
    }

    private static void Say(TextWriter writer, string line)
    {
        lock (writer)
        {
            writer.WriteLine(line);
        }
    }
}
