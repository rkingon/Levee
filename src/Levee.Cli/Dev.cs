using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Levee.Web.Vite;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev</c>: every Host and web of the app under <c>dotnet watch</c>, after one build of the solution and one
/// install of the webs' packages, so no two hosts install the same workspace together; each watch starts once the one
/// before it has built, so no two start by building the projects they share together. Each listens on the port <see cref="DevPorts"/>
/// gives it, and each web is given the Host's URL as its <see cref="PlatformSetting"/>; once all of them listen, it says
/// where. Each web's host runs its own Vite on a port it picks. Every line is prefixed with its project; Ctrl+C stops them
/// all, each with everything it started.
/// </summary>
internal static partial class Dev
{
    public const string Command = "dev";

    /// <summary>A project dev runs: a Host, or a web (a Web project that's a process, not the shared library).</summary>
    internal sealed record Runnable(string Name, string Project, bool Web);

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        // Its real path, as check's: Razor names a component by its path from the project, and the two disagree through a link (macOS's /tmp and /var).
        var root = Check.RealPath(Files.AppRoot(workingDirectory));
        var all = Find(root);
        var chosen = Choose(all, args.Positionals(0));
        var ports = DevPorts.Assign(chosen, DevPorts.Flags(args.Options("port"), all), DevPorts.Settings, DevPorts.Remembered(root), DevPorts.Free, DevPorts.Holder);
        DevPorts.Remember(root, ports);
        if (chosen.Any(r => r.Web) && NodeProblem(NodeVersion()) is { } problem)
        {
            throw new CliException(problem);
        }
        var installs = Installs(chosen, PackageManager.Runs);
        var unset = args.Flag("no-database") ? new Dictionary<Runnable, IReadOnlyList<string>>()
            : DevDatabase.Unset(chosen, DevDatabase.Read(root).Jobs, Environment.GetEnvironmentVariable);
        var names = DevDatabase.For(Path.GetFileNameWithoutExtension(Directory.GetFiles(root, "*.slnx").Concat(Directory.GetFiles(root, "*.sln")).First()));
        DevDatabase.Started? database = null;
        if (unset.Count > 0 || args.Flag("reset-database"))
        {
            // Before the build, so a Docker that isn't running fails the run at once, and a container just made initializes meanwhile.
            var remembered = DevPorts.Remembered(root).TryGetValue(names.Container, out var last) ? last : (int?)null;
            database = await DevDatabase.StartAsync(new DevDatabase.Cli(), names, args.Flag("reset-database"),
                moved => DevDatabase.Port(moved ?? remembered, [.. ports.Select(p => p.Port)], DevPorts.Free), ct);
            DevPorts.Remember(root, names.Container, database.Port);
        }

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
        var solution = Directory.GetFiles(root, "*.slnx").Concat(Directory.GetFiles(root, "*.sln")).First();
        if (!args.Flag("no-build"))
        {
            output.WriteLine($"dotnet build {Path.GetFileName(solution)}");
            var built = await Child.RunAsync(Child.Dotnet(["build", solution, "-nologo", "-v:q", .. Child.NoBuildServers], root), Child.Build, stop.Token,
                line => Say(output, line), line => Say(error, line));
            if (built.Code != 0)
            {
                error.WriteLine($"The build failed (exit {built.Code}): what it said is above. Fix: correct it, then run dotnet levee dev again.");
                return built.Code;
            }
        }
        var connections = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (database is not null && unset.Count > 0)
        {
            var app = DevDatabase.Read(root);
            var owner = DevDatabase.Connection(names, database.Port);
            var provisioned = await DevDatabase.ProvisionAsync(app, new DevDatabase.Npgsql(owner), owner, root,
                async (start, token) => await Child.RunAsync(start, Child.Build, token) is var ran ? (ran.Code, ran.Said) : default, stop.Token);
            output.WriteLine(DevDatabase.Said(names, database, provisioned, [.. unset.Keys], app.Jobs));
            foreach (var (host, settings) in unset)
            {
                connections[host.Project] = DevDatabase.Variables(settings, names, database.Port);
                if (DevDatabase.Others(host.Project, Environment.GetEnvironmentVariable) is { Count: > 0 } others)
                {
                    output.WriteLine($"  {host.Name}'s {string.Join(" and ", others.Select(o => $"Postgres:Logins:{o}"))} {(others.Count == 1 ? "is" : "are")} unset, and dev "
                        + "provisions only the app's role and the jobs role. Fix: set each login's Username and Password to the role it names, in the Host's "
                        + "appsettings.Development.json or its user secrets.");
                }
            }
        }
        else if (database is not null)
        {
            output.WriteLine($"Postgres: {names.Container} {database.Did}, and left empty: every Host dev runs names a Postgres:Host of its own.");
        }
        output.WriteLine($"Running {string.Join(", ", chosen.Select(r => r.Name))} under dotnet watch; Ctrl+C stops them all.");
        return await RunAllAsync([.. Commands(ports, root, Variables(Environment.GetEnvironmentVariable), connections).Select(c => (c.Runnable.Name, c.Start))], output, stop.Token,
            () => Say(output, Listening(ports)));
    }

    /// <summary>
    /// What dev sets for every process beside what it inherits. Each is a property of every build its watch runs too, so
    /// none is named as one MSBuild or the SDK reads.
    /// </summary>
    internal static Dictionary<string, string> Variables(Func<string, string?> inherited)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1",
            // Its "Now listening on:" is how dev knows each is up, and when the next watch may start: an app's settings
            // that quiet it would hold the rest. Not a property name, for its dots.
            [LifetimeVariable] = "Information",
        };
        if (inherited("ASPNETCORE_ENVIRONMENT") is null && inherited("DOTNET_ENVIRONMENT") is null)
        {
            // A launch profile says its own; a Host with none would otherwise run as Production.
            variables["ASPNETCORE_ENVIRONMENT"] = "Development";
        }
        return variables;
    }

    /// <summary>
    /// Each process's <c>dotnet watch</c>, listening on its port (<c>--urls</c>, over what its launch profile says), each web
    /// given the Host's URL as its <see cref="PlatformSetting"/> when dev runs one Host.
    /// </summary>
    /// <param name="each">What a process is given beside it, by its project: a Host's connection strings to the database dev provisioned.</param>
    internal static IReadOnlyList<(Runnable Runnable, ProcessStartInfo Start)> Commands(IReadOnlyList<DevPorts.Assigned> ports, string root,
        IReadOnlyDictionary<string, string> environment, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? each = null)
    {
        var hosts = ports.Where(p => !p.Runnable.Web).ToList();
        return
        [
            .. ports.Select(p =>
            {
                var set = new Dictionary<string, string>(environment, StringComparer.Ordinal);
                if (p.Runnable.Web && hosts.Count == 1)
                {
                    set[PlatformVariable] = hosts[0].Url;
                }
                foreach (var (name, value) in each?.GetValueOrDefault(p.Runnable.Project) ?? new Dictionary<string, string>())
                {
                    set[name] = value;
                }
                return (p.Runnable, Child.Dotnet(["watch", "--project", p.Runnable.Project, "--non-interactive", "--", "--urls", p.Url], root, set));
            }),
        ];
    }

    /// <summary>The level of the log that says an app listens, as the variable dev sets: over any the app's settings give it.</summary>
    internal const string LifetimeVariable = "Logging__LogLevel__Microsoft.Hosting.Lifetime";

    /// <summary>The setting a web reads its Host's URL from, as generate web writes it: in Levee's section, so no one else's.</summary>
    internal const string PlatformSetting = "Levee:Platform";

    /// <summary>
    /// <see cref="PlatformSetting"/> as the environment variable dev sets. Every variable a build runs with is an MSBuild
    /// property too: a bare <c>Platform</c> is MSBuild's CPU platform, and a web given it built for a CPU named by a URL.
    /// </summary>
    internal const string PlatformVariable = "Levee__Platform";

    /// <summary>Where each process listens, once they all do: the list a developer opens them from.</summary>
    internal static string Listening(IReadOnlyList<DevPorts.Assigned> ports)
    {
        var width = ports.Max(p => p.Runnable.Name.Length);
        return "Listening (Ctrl+C stops them all):" + string.Concat(ports.Select(p =>
            $"\n  {p.Runnable.Name.PadRight(width)}  {p.Url}{(p.Moved is { } moved ? $"  (moved: {moved.ToString(CultureInfo.InvariantCulture)}, its port last time, was taken)" : "")}"));
    }

    /// <summary>The app's Hosts and webs, by their <c>LeveeRole</c>; a Web project is a web when it's a process (Sdk.Web).</summary>
    internal static IReadOnlyList<Runnable> Find(string root)
    {
        var app = Directory.GetFiles(root, "*.slnx").Concat(Directory.GetFiles(root, "*.sln")).Select(Path.GetFileNameWithoutExtension).FirstOrDefault();
        string Short(string project)
        {
            var name = Path.GetFileNameWithoutExtension(project);
            return app is not null && name.StartsWith(app + ".", StringComparison.Ordinal) ? name[(app.Length + 1)..] : name;
        }
        return
        [
            .. Files.ProjectsOf(root, "Host").Select(p => new Runnable(Short(p), p, Web: false)),
            .. Files.ProjectsOf(root, "Web").Where(p => File.ReadAllText(p).Contains("Sdk=\"Microsoft.NET.Sdk.Web\"", StringComparison.Ordinal))
                .Select(p => new Runnable(Short(p), p, Web: true)),
        ];
    }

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

    private static ProcessStartInfo Start(IReadOnlyList<string> command, string directory)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", ["/c", .. command]) : new ProcessStartInfo(command[0], command.Skip(1));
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

    private static string? NodeVersion()
    {
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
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
    /// and calls <paramref name="listening"/> once every one has listened. Each starts once the one before it has built (its
    /// watch started the app or said its build failed, the app listened, or it ended): a watch builds everything its project
    /// references before it starts the app, and two started together build what they share at once, one failing on a file
    /// the other holds. A failure before a process is up is reported at once with its last lines: the app under a watch
    /// exiting before it listened, or its build failing, leaves the rest running, since the watch starts it again on the
    /// save that fixes it; a watch itself ending before it listened stops them all, since nothing would start it again. One
    /// that ends after it listened is said, and the rest go on. Stopped, every process is killed with everything it started.
    /// </summary>
    internal static async Task<int> RunAllAsync(IReadOnlyList<(string Name, ProcessStartInfo Start)> processes, TextWriter output, CancellationToken ct,
        Action? listening = null)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var width = processes.Max(p => p.Name.Length);
        var listened = new HashSet<string>(StringComparer.Ordinal);
        var up = processes.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int? ended = null;
        var codes = await Task.WhenAll(processes.Select(async (p, i) =>
        {
            var prefix = $"{p.Name.PadRight(width)} | ";
            var recent = new Queue<string>();
            bool Listened()
            {
                lock (listened)
                {
                    return listened.Contains(p.Name);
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
                if (line.Contains("Now listening on:", StringComparison.Ordinal))
                {
                    bool all;
                    lock (listened)
                    {
                        all = listened.Add(p.Name) && listened.Count == processes.Count;
                    }
                    if (all)
                    {
                        listening?.Invoke();
                    }
                    up[i].TrySetResult();
                }
                else if (!stopping.IsCancellationRequested && Watched(line) is { } failure)
                {
                    if (failure.Build || !Listened())
                    {
                        Say(output, Report(p.Name, failure, Last()));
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
                if (Listened())
                {
                    Say(output, $"{prefix}exited ({ran.Code})");
                    return ran.Code;
                }
                lock (listened)
                {
                    ended ??= ran.Code == 0 ? 1 : ran.Code;
                }
                Say(output, Ended(p.Name, ran.Code, Last()));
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

    internal static string Report(string name, Failure failure, IReadOnlyList<string> last) =>
        (failure.Build ? $"{name}'s build failed under dotnet watch." : $"{name} exited ({Code(failure.Code)}) before it listened.")
        + " Its last lines:" + Lines(last)
        + $"\n  Fix: correct what they say and save: dotnet watch builds and starts {name} again, and the rest go on running.";

    internal static string Ended(string name, int code, IReadOnlyList<string> last) =>
        $"{name}'s dotnet watch ended ({Code(code)}) before {name} listened, so dev stops the rest. Its last lines:" + Lines(last)
        + "\n  Fix: correct what they say, then run dotnet levee dev again.";

    // A runtime that can't start exits with an HRESULT, which is looked up in hex.
    private static string Code(int? code) => code switch
    {
        null => "its exit code unknown",
        < 0 => $"exit {code.Value.ToString(CultureInfo.InvariantCulture)}, 0x{code.Value.ToString("X8", CultureInfo.InvariantCulture)}",
        _ => $"exit {code.Value.ToString(CultureInfo.InvariantCulture)}",
    };

    private static string Lines(IReadOnlyList<string> last) => last.Count == 0 ? " (none)" : string.Concat(last.Select(l => $"\n    {l}"));

    /// <summary>Ctrl+C (and a terminal closing, or a kill) stops the processes rather than this alone, so none is left running.</summary>
    private static Registrations Signals(CancellationTokenSource stop, TextWriter output)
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
