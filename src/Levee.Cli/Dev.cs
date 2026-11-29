using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Levee.Web.Vite;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev</c>: every Host and web of the app under <c>dotnet watch</c> at once, after one build of the solution,
/// so no two watches build the same project together, and one install of the webs' packages, so no two hosts install the
/// same workspace together. Each web's host runs its own Vite on a port it picks. Every line is prefixed with its project;
/// Ctrl+C stops them all, each with everything it started.
/// </summary>
internal static class Dev
{
    public const string Command = "dev";

    /// <summary>A project dev runs: a Host, or a web (a Web project that's a process, not the shared library).</summary>
    internal sealed record Runnable(string Name, string Project, bool Web);

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var root = Files.AppRoot(workingDirectory);
        var chosen = Choose(Find(root), args.Positionals(0));
        if (chosen.Any(r => r.Web) && NodeProblem(NodeVersion()) is { } problem)
        {
            throw new CliException(problem);
        }
        var installs = Installs(chosen, PackageManager.Runs);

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
            var built = await Child.RunAsync(Child.Dotnet(["build", solution, "-nologo", "-v:q"], root), Child.Build, stop.Token,
                line => Say(output, line), line => Say(error, line));
            if (built.Code != 0)
            {
                error.WriteLine($"The build failed (exit {built.Code}): what it said is above. Fix: correct it, then run dotnet levee dev again.");
                return built.Code;
            }
        }
        output.WriteLine($"Running {string.Join(", ", chosen.Select(r => r.Name))} under dotnet watch; Ctrl+C stops them all.");
        var environment = new Dictionary<string, string> { ["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1" };
        if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is null && Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is null)
        {
            // A launch profile says its own; a Host with none would otherwise run as Production.
            environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        }
        return await RunAllAsync([.. chosen.Select(r => (r.Name, Child.Dotnet(["watch", "--project", r.Project, "--non-interactive"], root, environment)))],
            output, stop.Token);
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

    /// <summary>
    /// Runs each process until it ends or <paramref name="ct"/> stops them all, each line it writes prefixed with its name.
    /// A process that ends on its own is said, and the rest go on. Stopped, every process is killed with everything it started.
    /// </summary>
    internal static async Task<int> RunAllAsync(IReadOnlyList<(string Name, ProcessStartInfo Start)> processes, TextWriter output, CancellationToken ct)
    {
        var width = processes.Max(p => p.Name.Length);
        var codes = await Task.WhenAll(processes.Select(async p =>
        {
            var prefix = $"{p.Name.PadRight(width)} | ";
            try
            {
                var ran = await Child.RunAsync(p.Start, Timeout.InfiniteTimeSpan, ct, line => Say(output, prefix + line), line => Say(output, prefix + line));
                Say(output, $"{prefix}exited ({ran.Code})");
                return ran.Code;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return 0;
            }
        }));
        return ct.IsCancellationRequested ? 0 : codes.FirstOrDefault(c => c != 0);
    }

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
