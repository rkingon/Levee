using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Levee.Cli.Tests;

/// <summary>
/// A fresh scaffold with two webs, run by <c>dotnet levee dev</c> with nothing configured: dev provisions its database in
/// Docker, and the Host it starts answers a member's operation through the pipeline, as the app's role, in a tenant the owner
/// made them a member of, on Levee's packages packed from this build, its first migration applied by dotnet ef; and serves an operation generated into a new folder
/// while it runs. Skipped without Docker.
/// </summary>
public sealed partial class ScaffoldDevTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-scaffold-").FullName;

    // Its own app name, so its container and volume are no other run's.
    private readonly string _name = $"Acme.Dev{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>The database dev makes for the scaffold's checkout, as dev names it from the app's real path.</summary>
    private DevDatabase.Names Database => DevDatabase.For(_name, Check.RealPath(Path.Combine(_dir, _name)));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Every restore of the app, the watches' included, into the run's own folder, everything else from the machine's. A
    /// property, not nuget.config's globalPackagesFolder: dev runs in this process, so its builds inherit any NUGET_PACKAGES,
    /// which outranks the config and would put Levee's packages, at the version every scaffold test shares, in the machine's.
    /// </summary>
    private async Task RestoreApart(string app)
    {
        await Edit(Path.Combine(app, "Directory.Build.props"), "<TargetFramework>", $"<RestorePackagesPath>{Path.Combine(_dir, "restored")}</RestorePackagesPath>\n    <TargetFramework>");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);
    }

    /// <summary>
    /// The app's dotnet ef, which dev runs as the owner to apply its first migration where it has no Tool. The CLI's own entry
    /// is taken out first: this test runs dev in-process, and the version the scaffold pinned it at is no feed's.
    /// </summary>
    private async Task RestoreDotnetEf(string app)
    {
        var manifest = Path.Combine(app, ".config", "dotnet-tools.json");
        var tools = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(manifest, Ct))!;
        tools["tools"]!.AsObject().Remove("levee.cli");
        await File.WriteAllTextAsync(manifest, tools.ToJsonString(), Ct);
        var restored = await Processes.DotnetAsync(app, ["tool", "restore"], _steps.Next("tool restore"), Ct);
        Assert.True(restored.Code == 0, restored.Output);
    }

    internal const int Timeout = 35 * 60_000;

    // dev's own steps: the webs' install, the solution's build on a cold cache, three watches building and starting.
    internal static Steps Plan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)), ("tool restore", TimeSpan.FromMinutes(2)), ("dev", TimeSpan.FromMinutes(15)), ("operation", TimeSpan.FromMinutes(1)),
        ("watch", TimeSpan.FromMinutes(4)));

    private readonly Steps _steps = Plan();

    public void Dispose()
    {
        // A run skipped before it scaffolded made nothing, and there's no path to name it by.
        string[][] removals = Directory.Exists(Path.Combine(_dir, _name))
            ? [["rm", "--force", "--volumes", Database.Container], ["volume", "rm", "--force", Database.Volume]] : [];
        foreach (var args in removals)
        {
            try
            {
                using var docker = Process.Start(new ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
                docker.WaitForExit(TimeSpan.FromMinutes(1));
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
        Directory.Delete(_dir, recursive: true);
    }

    private static async Task Edit(string path, string from, string to)
    {
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    private static async Task Levee(string directory, params string[] args)
    {
        using var said = new StringWriter();
        Assert.True(await global::Levee.Cli.Cli.RunAsync(args, said, said, directory, ct: Ct) == 0, said.ToString());
    }

    [Fact(Timeout = Timeout)]
    public async Task Dev_with_nothing_configured_provisions_the_database_and_the_Host_answers_a_members_operation_and_one_generated_as_it_runs()
    {
        if (Docker() is { } why)
        {
            Assert.Skip($"dev provisions the app's database in Docker: {why}.");
        }
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);

        await Levee(_dir, "new", _name, "--web", "Portal", "--web", "Admin", "--package-source", packages, "--no-build");
        var app = Path.Combine(_dir, _name);
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        await RestoreApart(app);
        await RestoreDotnetEf(app);
        // A member's operation, scoped to their tenant, answering from its transaction on the database.
        await File.WriteAllTextAsync(Path.Combine(app, "src", $"{_name}.Contracts", "Health", "Greeting.cs"),
            $"namespace {_name}.Contracts.Health;\n\npublic sealed record Greeting(string Text, DateTimeOffset At);\n", Ct);
        await Levee(app, "generate", "operation", "health.greet", "Greet", "--result", "Greeting", "--scoped-by", "Tenant", "--access", "member", "--summary", "Greets a tenant's member.");
        await File.WriteAllTextAsync(Path.Combine(app, "src", $"{_name}.Application", "Health", "GreetHandler.cs"), $$"""
            using Levee;
            using {{_name}}.Contracts.Health;

            namespace {{_name}}.Application.Health;

            internal sealed class GreetHandler : IOperationHandler<Greet, Greeting>
            {
                public Task<Result<Greeting>> HandleAsync(Greet operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<Greeting>>(new Greeting($"Hello {context.Principal.Subject} of {context.Scope.Key}", context.Now));
            }

            """, Ct);

        // Without Node.js and pnpm, the Host alone: the webs' Vite is what needs them.
        string[] dev = Node() is null ? ["dev"] : ["dev", "Host"];
        var said = new Said();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = global::Levee.Cli.Cli.RunAsync(dev, said, said, app, ct: stop.Token);
        try
        {
            await UntilListening(running, said, _steps.Next("dev"));
            var provisioned = Provisioned().Match(said.Text);
            Assert.True(provisioned.Success, said.Text);
            Assert.Equal((Database.Container, Database.Database), (provisioned.Groups["container"].Value, provisioned.Groups["database"].Value));
            var host = HostUrl().Match(said.Text).Groups[1].Value;
            // The first member of acme, as the app's Tool would make one: the token names a subject alone.
            await using (var owner = new Npgsql.NpgsqlConnection(new Npgsql.NpgsqlConnectionStringBuilder
                {
                    Host = "127.0.0.1", Port = int.Parse(provisioned.Groups["port"].Value, CultureInfo.InvariantCulture), Database = Database.Database,
                    Username = DevDatabase.Owner, Password = OwnerSetup.Password,
                }.ConnectionString))
            {
                await owner.OpenAsync(Ct);
                await using var transaction = await owner.BeginTransactionAsync(Ct);
                Assert.True(await global::Levee.EntityFrameworkCore.LeveeOwner.GrantMembershipAsync(transaction, "acme", "ada", ["owner"], Ct));
                await transaction.CommitAsync(Ct);
            }

            using var http = new HttpClient { BaseAddress = new Uri(host), Timeout = _steps.Next("operation") };
            var token = "levee-dev." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"ada"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            using var request = new HttpRequestMessage(HttpMethod.Post, "/ops/health.greet") { Content = new StringContent("""{"tenant":"acme"}""", Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new("Bearer", token);
            using var answered = await http.SendAsync(request, Ct);
            var body = await answered.Content.ReadAsStringAsync(Ct);
            Assert.True(answered.IsSuccessStatusCode, $"{(int)answered.StatusCode}: {body}\n{said.Text}");
            Assert.Contains("Hello ada of acme", body, StringComparison.Ordinal);

            using var other = new HttpRequestMessage(HttpMethod.Post, "/ops/health.greet") { Content = new StringContent("""{"tenant":"globex"}""", Encoding.UTF8, "application/json") };
            other.Headers.Authorization = new("Bearer", token);
            using var refused = await http.SendAsync(other, Ct);
            Assert.Equal(403, (int)refused.StatusCode);
            Assert.Contains("\"scope.member\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            // No caller is 401, not the 403 of one the policy doesn't grant.
            using var anonymous = await http.PostAsync("/ops/health.greet", new StringContent("""{"tenant":"acme"}""", Encoding.UTF8, "application/json"), Ct);
            Assert.Equal(401, (int)anonymous.StatusCode);

            // An operation generated into folders the running Host's projects didn't have: the watch rebuilds it, and the Host
            // serves its handler, not yet implemented, where it answered operation.unknown.
            await Levee(app, "generate", "operation", "billing.charge", "Charge", "--access", "anyone", "--unscoped", "--summary", "Checks the watch.");
            var watching = _steps.Next("watch");
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            watch.CancelAfter(watching);
            var served = "";
            try
            {
                while (!served.Contains("\"not_implemented\"", StringComparison.Ordinal))
                {
                    await Task.Delay(1000, watch.Token);
                    try
                    {
                        using var charge = await http.PostAsync("/ops/billing.charge", new StringContent("{}", Encoding.UTF8, "application/json"), watch.Token);
                        served = await charge.Content.ReadAsStringAsync(watch.Token);
                    }
                    // Restarting, the Host isn't listening for a moment.
                    catch (HttpRequestException restarting)
                    {
                        served = restarting.Message;
                    }
                }
            }
            catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
            {
                Assert.Fail($"dev didn't serve billing.charge within {watching}; it last answered: {served}\n{said.Text}");
            }
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }

    /// <summary>
    /// Waits for dev to say every process listens. Past <paramref name="limit"/>, or ended first, the test fails with what dev
    /// said, the step it was in, and the processes running then: a stall in CI names what it waited on.
    /// </summary>
    private static async Task UntilListening(Task<int> running, Said said, TimeSpan limit)
    {
        using var until = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        until.CancelAfter(limit);
        try
        {
            while (!said.Text.Contains("Listening (Ctrl+C", StringComparison.Ordinal) && !running.IsCompleted)
            {
                await Task.Delay(500, until.Token);
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            Assert.Fail($"dev didn't say its processes listen within {limit}, {Step(said.Text)}. What it said:\n{said.Text}\nRunning:\n{ProcessTree()}");
        }
        Assert.False(running.IsCompleted, said.Text);
    }

    /// <summary>
    /// The step of dev's a stall is in, by the last of its own lines it said: a timeout alone doesn't say whether it waited on
    /// Docker, an install, the build or a watch, and each has its own suspects.
    /// </summary>
    private static string Step(string said) =>
        said.Contains("Running ", StringComparison.Ordinal) ? "its watches running, not yet all listening"
        : said.Contains("Postgres: ", StringComparison.Ordinal) ? "the database provisioned, its watches not yet started"
        : said.Contains("dotnet build ", StringComparison.Ordinal) ? "building the solution, or provisioning the database after it"
        : said.Contains(" install (in ", StringComparison.Ordinal) ? "installing the webs' packages"
        : "starting the database's container, before any install or build";

    private static string ProcessTree()
    {
        if (OperatingSystem.IsWindows())
        {
            return "(not listed on Windows)";
        }
        if (OperatingSystem.IsLinux())
        {
            return Proc();
        }
        try
        {
            using var ps = Process.Start(new ProcessStartInfo("ps", ["-eo", "pid,ppid,stat,etime,args"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            var listed = ps.StandardOutput.ReadToEnd();
            ps.WaitForExit(TimeSpan.FromSeconds(30));
            return listed;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return $"(ps couldn't run: {e.Message})";
        }
    }

    /// <summary>
    /// Every process: its parent, state, what it waits on in the kernel, and the pipes it holds (w for a write end), so a
    /// wait on a pipe's end names who holds it open.
    /// </summary>
    private static string Proc()
    {
        var listed = new StringBuilder();
        foreach (var dir in Directory.EnumerateDirectories("/proc").Where(d => int.TryParse(Path.GetFileName(d), out _)).OrderBy(d => int.Parse(Path.GetFileName(d), CultureInfo.InvariantCulture)))
        {
            try
            {
                var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                var command = File.ReadAllText(Path.Combine(dir, "cmdline")).Replace('\0', ' ').Trim();
                var wchan = File.ReadAllText(Path.Combine(dir, "wchan"));
                var pipes = new List<string>();
                foreach (var fd in Directory.EnumerateFiles(Path.Combine(dir, "fd")))
                {
                    var target = new FileInfo(fd).LinkTarget;
                    if (target?.StartsWith("pipe:", StringComparison.Ordinal) == true)
                    {
                        var flags = File.ReadAllLines(Path.Combine(dir, "fdinfo", Path.GetFileName(fd))).First(l => l.StartsWith("flags:", StringComparison.Ordinal));
                        var write = (Convert.ToInt32(flags["flags:".Length..].Trim(), 8) & 3) == 1;
                        pipes.Add($"{Path.GetFileName(fd)}{(write ? "w" : "r")}{target[5..]}");
                    }
                }
                listed.Append(CultureInfo.InvariantCulture, $"{Path.GetFileName(dir)} {fields[1]} {fields[0]} {wchan} [{string.Join(' ', pipes)}] {(command.Length > 300 ? command[..300] : command)}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return "pid ppid state wchan [fd pipes] command\n" + listed;
    }

    [GeneratedRegex(@"\n  Host +(http://localhost:\d+)")]
    private static partial Regex HostUrl();

    [GeneratedRegex(@"Postgres: (?<container>\S+) on 127\.0\.0\.1:(?<port>\d+), database (?<database>\S+), made, migrated \(Oxbow's tables installed, 1 migration applied")]
    private static partial Regex Provisioned();

    /// <summary>Why Docker can't run a container here, or null when it can.</summary>
    internal static string? Docker()
    {
        try
        {
            using var docker = Process.Start(new ProcessStartInfo("docker", ["info", "--format", "{{.ServerVersion}}"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            var said = docker.StandardError.ReadToEnd();
            return docker.WaitForExit(TimeSpan.FromSeconds(30)) && docker.ExitCode == 0 ? null : $"docker info failed ({said.Trim()})";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "docker isn't on the PATH";
        }
    }

    private static string? Node()
    {
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var version = node.StandardOutput.ReadToEnd();
            node.WaitForExit();
            return Dev.NodeProblem(version) is { } problem ? problem
                : global::Levee.Web.Vite.PackageManager.Runs("pnpm") || global::Levee.Web.Vite.PackageManager.Runs("corepack") ? null : "no pnpm or corepack";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "Node.js isn't on the PATH";
        }
    }

    /// <summary>What dev says, from every process it runs at once, read while it runs.</summary>
    private sealed class Said : TextWriter
    {
        private readonly StringBuilder _text = new();

        public override Encoding Encoding => Encoding.UTF8;

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
            }
        }

        public override void Write(string? value)
        {
            lock (_text)
            {
                _text.Append(value);
            }
        }
    }
}
