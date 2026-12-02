using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary><c>dotnet levee dev</c>'s choices, and its runner over processes that are cheap to start.</summary>
public sealed class DevTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly Dev.Runnable Host = new("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);
    private static readonly Dev.Runnable Site = new("Site", "/app/src/Acme.Site/Acme.Site.csproj", Web: true);

    [Fact]
    public async Task It_finds_the_apps_hosts_and_webs_but_not_the_shared_web_library()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));

        var found = Dev.Find(Path.Combine(_dir, "Acme.Billing"));

        Assert.Equal(new[] { ("Host", false), ("Site", true) }, found.Select(r => (r.Name, r.Web)));
    }

    [Fact]
    public void Names_choose_by_the_short_or_the_whole_name_and_none_chooses_all()
    {
        Assert.Equal(new[] { Host, Site }, Dev.Choose([Host, Site], []));
        Assert.Equal(new[] { Site }, Dev.Choose([Host, Site], ["site"]));
        Assert.Equal(new[] { Site, Host }, Dev.Choose([Host, Site], ["Acme.Site", "Host", "Site"]));
    }

    [Fact]
    public void A_name_thats_none_of_them_or_an_app_with_nothing_to_run_is_refused_with_its_fix()
    {
        var unknown = Assert.Throws<CliException>(() => Dev.Choose([Host, Site], ["Admin"]));
        var nothing = Assert.Throws<CliException>(() => Dev.Choose([], []));

        Assert.Equal("Admin isn't one of the app's Hosts or webs (Host, Site). Fix: name one of them, or none to run them all.", unknown.Message);
        Assert.Contains("The app has no Host or web to run", nothing.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", nothing.Message, StringComparison.Ordinal);
    }

    private static readonly Dev.Runnable Admin = new("Admin", "/app/src/Acme.Admin/Acme.Admin.csproj", Web: true);

    private static IReadOnlyList<DevPorts.Assigned> Assign(IReadOnlyList<Dev.Runnable> chosen, IReadOnlyDictionary<string, int>? flags = null,
        IReadOnlyDictionary<string, int>? settings = null, IReadOnlyDictionary<string, int>? remembered = null, params int[] taken) =>
        DevPorts.Assign(chosen, flags ?? new Dictionary<string, int>(), project => settings?.GetValueOrDefault(project) is { } port and > 0 ? port : null,
            remembered ?? new Dictionary<string, int>(), port => !taken.Contains(port), port => port == 5000 ? "ControlCenter (pid 619)" : null);

    [Fact]
    public void A_port_is_the_flags_then_its_settings_then_the_one_it_had_then_a_free_one()
    {
        var ports = Assign([Host, Site, Admin],
            flags: new Dictionary<string, int> { [Host.Project] = 5300 },
            settings: new Dictionary<string, int> { [Host.Project] = 5400, [Site.Project] = 5401 },
            remembered: new Dictionary<string, int> { ["Acme.Site"] = 5500, ["Acme.Admin"] = 5501 });

        Assert.Equal([(5300, DevPorts.Source.Flag), (5401, DevPorts.Source.Settings), (5501, DevPorts.Source.Remembered)], ports.Select(p => (p.Port, p.Source)));
        Assert.All(ports, p => Assert.Null(p.Moved));
    }

    [Fact]
    public void A_new_port_is_free_from_5100_up_and_keeps_clear_of_what_others_remember()
    {
        var ports = Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Admin"] = 5100 }, taken: [5101]);

        Assert.Equal([5102, 5103], ports.Select(p => p.Port));
        Assert.All(ports, p => Assert.Equal(DevPorts.Source.Chosen, p.Source));
    }

    [Fact]
    public void A_remembered_port_thats_taken_moves_and_says_so()
    {
        var ports = Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200, ["Acme.Site"] = 5201 }, taken: [5201]);

        Assert.Equal((5200, DevPorts.Source.Remembered, (int?)null), (ports[0].Port, ports[0].Source, ports[0].Moved));
        Assert.Equal((5100, DevPorts.Source.Chosen, (int?)5201), (ports[1].Port, ports[1].Source, ports[1].Moved));
        Assert.Contains("Site  http://localhost:5100  (moved: 5201, its port last time, was taken)", Dev.Listening(ports), StringComparison.Ordinal);
    }

    [Fact]
    public void A_port_chosen_on_purpose_thats_taken_refuses_the_run_naming_what_holds_it()
    {
        var flagged = Assert.Throws<CliException>(() => Assign([Host, Site], flags: new Dictionary<string, int> { [Site.Project] = 5000 }, taken: [5000]));
        var set = Assert.Throws<CliException>(() => Assign([Host, Site], settings: new Dictionary<string, int> { [Host.Project] = 5200, [Site.Project] = 5200 }));

        Assert.StartsWith("Site is to listen on port 5000 (--port Site=5000), which is taken by ControlCenter (pid 619). Fix: ", flagged.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev --port Site=NNNN", flagged.Message, StringComparison.Ordinal);
        Assert.StartsWith("Site is to listen on port 5200 (its launchSettings.json's applicationUrl), which is taken by Host, which dev runs too.", set.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_flag_names_a_project_by_either_name_and_refuses_what_isnt_one()
    {
        var flags = DevPorts.Flags(["Site=5101", "acme.host=5200"], [Host, Site]);
        Assert.Equal((5101, 5200, 2), (flags[Site.Project], flags[Host.Project], flags.Count));
        Assert.Contains("Fix: --port Site=5101", Assert.Throws<CliException>(() => DevPorts.Flags(["Site:5101"], [Host, Site])).Message, StringComparison.Ordinal);
        Assert.Contains("isn't one of the app's Hosts or webs (Host, Site)", Assert.Throws<CliException>(() => DevPorts.Flags(["Admin=5101"], [Host, Site])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_port_is_remembered_by_its_project_beside_the_others_in_a_file_that_ignores_itself()
    {
        DevPorts.Remember(_dir, Assign([Host], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 }));
        DevPorts.Remember(_dir, Assign([Site], remembered: DevPorts.Remembered(_dir)));

        Assert.Equal(new Dictionary<string, int> { ["Acme.Host"] = 5200, ["Acme.Site"] = 5100 }, DevPorts.Remembered(_dir));
        Assert.Equal(5100, Assign([Site], remembered: DevPorts.Remembered(_dir)).Single().Port);
        Assert.Contains("*", File.ReadAllText(Path.Combine(_dir, ".levee", ".gitignore")), StringComparison.Ordinal);
    }

    [Fact]
    public void Each_process_listens_where_its_given_and_each_web_is_given_the_Hosts_url()
    {
        var ports = Assign([Host, Site, Admin], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 });

        var commands = Dev.Commands(ports, "/app", new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Development" });

        Assert.Equal(["watch", "--project", Host.Project, "--non-interactive", "--", "--urls", "http://localhost:5200"], commands[0].Start.ArgumentList);
        Assert.False(commands[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.Equal("http://localhost:5200", commands[1].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("http://localhost:5200", commands[2].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("Development", commands[2].Start.Environment["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("--urls http://localhost:5100", string.Join(' ', commands[1].Start.ArgumentList.TakeLast(2)));
    }

    [Fact]
    public void With_no_Host_or_several_no_web_is_given_one()
    {
        var other = new Dev.Runnable("Jobs", "/app/src/Acme.Jobs/Acme.Jobs.csproj", Web: false);

        Assert.False(Dev.Commands(Assign([Site]), "/app", new Dictionary<string, string>())[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.False(Dev.Commands(Assign([Host, other, Site]), "/app", new Dictionary<string, string>())[2].Start.Environment.ContainsKey(Dev.PlatformVariable));
    }

    [Fact]
    public void A_port_its_settings_name_is_honored_and_one_its_settings_leave_to_dev_isnt()
    {
        var project = Path.Combine(_dir, "Acme.Site", "Acme.Site.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, "Acme.Site", "Properties"));
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "https://localhost:7101;http://localhost:5101" } } }""");
        Assert.Equal(5101, DevPorts.Settings(project));

        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0" } } }""");
        Assert.Null(DevPorts.Settings(project));
    }

    [Fact]
    public void A_port_something_listens_on_everywhere_isnt_free()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        Assert.False(DevPorts.Free(port));
    }

    [Fact]
    public async Task Outside_an_app_it_says_where_to_run_it()
    {
        using var error = new StringWriter();

        Assert.Equal(1, await global::Levee.Cli.Cli.RunAsync(["dev"], TextWriter.Null, error, _dir, ct: TestContext.Current.CancellationToken));
        Assert.Contains("No solution at or above", error.ToString(), StringComparison.Ordinal);
        Assert.Contains(" Fix: ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_webs_of_one_workspace_missing_their_vite_install_once_at_its_root()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--web", "Admin", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));
        var app = Path.Combine(_dir, "Acme.Billing");
        var webs = Dev.Find(app);

        static IEnumerable<(string, string)> Said(IReadOnlyList<(string Directory, IReadOnlyList<string> Command)> installs) =>
            installs.Select(i => (i.Directory, string.Join(' ', i.Command)));

        var both = Dev.Installs(webs, _ => true);
        var throughCorepack = Dev.Installs(webs, file => file == "corepack");
        Installed(Path.Combine(app, "src", "Acme.Billing.Site", "ui"));
        var one = Dev.Installs(webs, _ => true);
        Installed(Path.Combine(app, "src", "Acme.Billing.Admin", "ui"));

        Assert.Equal([(app, "pnpm install")], Said(both));
        Assert.Equal([(app, "corepack pnpm install")], Said(throughCorepack));
        Assert.Equal([(app, "pnpm install")], Said(one));
        Assert.Empty(Dev.Installs(webs, _ => true));
    }

    private static void Installed(string ui)
    {
        Directory.CreateDirectory(Path.Combine(ui, "node_modules", "vite", "bin"));
        File.WriteAllText(Path.Combine(ui, "node_modules", "vite", "bin", "vite.js"), "");
    }

    [Fact]
    public async Task Pnpm_missing_with_no_corepack_to_provide_it_is_refused_with_its_fix()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));
        var webs = Dev.Find(Path.Combine(_dir, "Acme.Billing"));

        var refused = Assert.Throws<CliException>(() => Dev.Installs(webs, _ => false));

        Assert.Contains("neither pnpm nor corepack, which provides it, is on the PATH", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: run corepack enable", refused.Message, StringComparison.Ordinal);
        Assert.Contains("npm install -g pnpm@10", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "node isn't on the PATH")]
    [InlineData("v18.20.0\n", "Node.js v18.20.0 is older than Vite runs on")]
    [InlineData("v22.11.0", "Node.js v22.11.0 is older than Vite runs on")]
    public void Node_missing_or_too_old_is_refused_with_its_fix(string? version, string said)
    {
        var problem = Dev.NodeProblem(version);

        Assert.Contains(said, problem, StringComparison.Ordinal);
        Assert.Contains("Fix: install Node.js 22 LTS", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v20.19.0")]
    [InlineData("v22.12.0")]
    [InlineData("v24.1.0")]
    public void Node_vite_runs_on_is_taken(string version) => Assert.Null(Dev.NodeProblem(version));

    [Fact(Timeout = 60_000)]
    public async Task Each_line_is_prefixed_with_its_process_and_stopping_kills_every_process_with_what_it_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var pids = Path.Combine(_dir, "pids");
        // Outliving the test, so only the kill ends it.
        ProcessStartInfo Started(string name) => new("sh", ["-c", $"sleep 300 & echo $! >> {pids}; echo {name} started; echo 'Now listening on: http://localhost:5200'; wait"]);

        var running = Dev.RunAllAsync([("Host", Started("host")), ("Site", Started("site"))], output, stop.Token);
        while (Count(output, "started") < 2)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        var said = Said(output);
        Assert.Contains("Host | host started", said, StringComparison.Ordinal);
        Assert.Contains("Site | site started", said, StringComparison.Ordinal);
        foreach (var pid in File.ReadAllLines(pids).Select(int.Parse))
        {
            await Processes.ExitedAsync(pid, TestContext.Current.CancellationToken);
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task A_process_that_ends_on_its_own_is_said_and_the_rest_go_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();

        var listed = 0;

        var running = Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 0.5; exit 3")), ("Site", Shell("echo 'Now listening on: http://localhost:5100'; sleep 30"))],
            output, stop.Token, () => Interlocked.Increment(ref listed));
        while (Count(output, "Host | exited (3)") < 1 || Count(output, "Site | Now listening") < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.False(running.IsCompleted);
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        Assert.Equal(1, listed);
        Assert.DoesNotContain("before it listened", Said(output), StringComparison.Ordinal);
    }

    private static ProcessStartInfo Shell(string script) => new("sh", ["-c", script]);

    [Theory(Timeout = 60_000)]
    [InlineData("Now listening on: http://localhost:5200")]
    [InlineData("dotnet watch : Waiting for changes")]
    [InlineData("dotnet watch : Fix the error to continue or press Ctrl+C to exit.")]
    public async Task Each_watch_starts_once_the_one_before_it_has_built_so_no_two_build_what_they_share_together(string built)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var done = Path.Combine(_dir, "done");
        var site = $"levee-dev-site-{Guid.NewGuid():N}";

        var running = Dev.RunAllAsync([
            ("Host", Shell($"echo building; while [ ! -e {done} ]; do sleep 0.05; done; echo '{built}'; sleep 300")),
            ("Site", Shell($": {site}; echo 'Now listening on: http://localhost:5100'; sleep 300"))], output, stop.Token);
        try
        {
            while (Count(output, "Host | building") < 1)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.False(Running(site), "Site started while Host's watch was still building.");
            await File.WriteAllTextAsync(done, "", TestContext.Current.CancellationToken);
            while (Count(output, "Site | Now listening") < 1)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            await stop.CancelAsync();
            Assert.Equal(0, await running);
        }
    }

    private static bool Running(string marker)
    {
        using var pgrep = Process.Start(new ProcessStartInfo("pgrep", ["-f", marker]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        pgrep.WaitForExit();
        return pgrep.ExitCode == 0;
    }

    [Fact(Timeout = 60_000)]
    public async Task A_watch_that_ends_before_it_listened_is_reported_with_its_last_lines_and_stops_the_rest()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var output = new StringWriter();
        var lines = string.Concat(Enumerable.Range(1, Dev.Recent + 5).Select(i => $"echo line {i}; "));

        var code = await Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 30")), ("Site", Shell($"{lines}exit 3"))],
            output, TestContext.Current.CancellationToken);

        Assert.Equal(3, code);
        var said = Said(output);
        var report = said[said.IndexOf("Site's dotnet watch ended", StringComparison.Ordinal)..];
        Assert.StartsWith("Site's dotnet watch ended (exit 3) before Site listened, so dev stops the rest. Its last lines:\n    line 6\n", report, StringComparison.Ordinal);
        Assert.Contains($"\n    line {Dev.Recent + 5}\n  Fix: correct what they say, then run dotnet levee dev again.", report, StringComparison.Ordinal);
        Assert.DoesNotContain("    line 5\n", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Host | exited", said, StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task An_app_that_exits_or_a_build_that_fails_under_its_watch_is_reported_at_once_and_the_rest_go_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        // As dotnet watch writes them: the app it ran exited with a runtime's HRESULT, and a build failed; each waits for a save.
        // Its frames more than a report repeats, which would push the exception's message out of it.
        var frames = string.Concat(Enumerable.Range(1, Dev.Recent + 5).Select(i => $"echo '   at Program.Frame{i}()'; "));
        var crashed = Shell($"echo 'Unhandled exception. System.BadImageFormatException'; {frames}echo '   --- End of stack trace from previous location ---'; "
            + "echo 'dotnet watch : [Acme.Site (net10.0)] Exited with error code -2147450743'; "
            + "echo 'dotnet watch : Waiting for a file to change before restarting ...'; sleep 30");
        var broken = Shell("echo 'Program.cs(4,22): error CS1525: Invalid expression term'; echo 'Build FAILED.'; "
            + "echo 'dotnet watch : Fix the error to continue or press Ctrl+C to exit.'; sleep 30");

        var running = Dev.RunAllAsync([("Admin", broken), ("Site", crashed)], output, stop.Token);
        while (Count(output, "Fix: correct what they say and save") < 2)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.False(running.IsCompleted);
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        var said = Said(output);
        Assert.Contains("Site exited (exit -2147450743, 0x80008089) before it listened. Its last lines:\n    Unhandled exception. System.BadImageFormatException\n"
            + "    dotnet watch : [Acme.Site (net10.0)] Exited with error code -2147450743\n"
            + "  Fix: correct what they say and save: dotnet watch builds and starts Site again, and the rest go on running.", said, StringComparison.Ordinal);
        Assert.Contains("Admin's build failed under dotnet watch. Its last lines:\n    Program.cs(4,22): error CS1525: Invalid expression term\n    Build FAILED.\n", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dotnet watch : [Acme.Site (net10.0)] Exited with error code 134", false, 134)]
    [InlineData("dotnet watch ❌ [Acme.Site (net10.0)] Exited with error code -2147450743", false, -2147450743)]
    [InlineData("dotnet watch : [Acme.Site (net10.0)] Exited", false, 0)]
    [InlineData("dotnet watch : Exited with unknown error code", false, null)]
    [InlineData("dotnet watch : Fix the error to continue or press Ctrl+C to exit.", true, null)]
    public void A_watchs_failure_is_read_from_its_line(string line, bool build, int? code) => Assert.Equal(new Dev.Failure(build, code), Dev.Watched(line));

    [Fact]
    public void A_watch_that_started_its_app_is_read_from_its_line()
    {
        Assert.True(Dev.Launched("dotnet watch : Waiting for changes"));
        Assert.True(Dev.Launched("dotnet watch ⌚ Waiting for changes"));
        Assert.False(Dev.Launched("dotnet watch : Waiting for a file to change before restarting ..."));
        Assert.False(Dev.Launched("info: Waiting for changes"));
    }

    [Theory]
    [InlineData("dotnet watch : Unable to apply changes due to compilation errors.")]
    [InlineData("dotnet watch : Waiting for a file to change before restarting ...")]
    [InlineData("info: Exited with error code 3")]
    [InlineData("dotnet watch : Build succeeded: Acme.Site")]
    public void A_line_that_isnt_a_watchs_failure_isnt_read_as_one(string line) => Assert.Null(Dev.Watched(line));

    private static string Said(StringWriter output)
    {
        lock (output)
        {
            return output.ToString();
        }
    }

    private static int Count(StringWriter output, string part) => Said(output).Split(part).Length - 1;
}
