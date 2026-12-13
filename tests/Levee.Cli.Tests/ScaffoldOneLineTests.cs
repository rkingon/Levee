using System.Xml.Linq;

namespace Levee.Cli.Tests;

/// <summary>
/// The quickstart as a person or an agent runs it: <c>dotnet tool exec</c> (<c>dnx</c>) runs the tool from a feed without
/// installing it, and <c>new</c> writes the app, pins the version that ran, restores it and builds it. Both forms the docs
/// give, pinned (<c>Levee.Cli@version</c>) and the newest prerelease, on Levee's packages packed from this build at a
/// version no restore has seen; then every command of the quickstart's marked blocks, read from the page, in its order.
/// </summary>
public sealed class ScaffoldOneLineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-one-line-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    internal const int Timeout = 125 * 60_000;

    // Generous for a cold runner, which restores what the machine's cache lacks.
    internal static Steps Plan() => new(Timeout, [
        ("pack", TimeSpan.FromMinutes(4)), ("pack the tool", TimeSpan.FromMinutes(5)),
        ("every flag reaches new", TimeSpan.FromMinutes(3)), ("--jobs and --no-jobs", TimeSpan.FromMinutes(1)), ("--ask and --defaults", TimeSpan.FromMinutes(1)),
        ("pinned", TimeSpan.FromMinutes(12)),
        .. Quickstart.Commands(RepoRoot()).Where(c => c[0] != "cd").Select(c => (Quickstart.Line(c), Quickstart.Limit(c))),
        ("brief", TimeSpan.FromMinutes(2)), ("diff", TimeSpan.FromMinutes(2)), ("pipeline test", TimeSpan.FromMinutes(4)), ("unit tests", TimeSpan.FromMinutes(1)),
    ]);

    private readonly Steps _steps = Plan();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }

    [Fact(Timeout = Timeout)]
    public async Task The_one_line_writes_restores_and_builds_an_app_pinned_to_the_version_that_ran_named_or_newest()
    {
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);
        // Its own copy of the feed: the tool packed below replaces the one packed with the rest.
        var feed = Directory.CreateDirectory(Path.Combine(_dir, "feed")).FullName;
        foreach (var package in Directory.EnumerateFiles(packages))
        {
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        }
        string[] quiet = ["-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"];
        // The tool built again at this version, apart from the repo's outputs: the version it pins is the one its own build
        // says, which a pack of this build without building it wouldn't change.
        var tool = await Processes.DotnetAsync(RepoRoot(), ["pack", Path.Combine("src", "Levee.Cli", "Levee.Cli.csproj"), "-c", Configuration, $"-p:Version={version}",
            "--artifacts-path", Path.Combine(_dir, "artifacts"), "-o", feed, .. quiet], _steps.Next("pack the tool"), Ct);
        Assert.True(tool.Code == 0, tool.Output);

        // Restored into the run's own folder (NUGET_PACKAGES outranks any config), everything else found where the machine's
        // restores already put it, by a config above the apps that theirs add to.
        var work = Directory.CreateDirectory(Path.Combine(_dir, "work")).FullName;
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await File.WriteAllTextAsync(Path.Combine(work, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
            </configuration>
            """, Ct);
        var environment = new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") };

        // Every one of new's flags reaches it through dotnet tool exec, which keeps some names for itself (--interactive,
        // --yes): each is seen in what's written, or in the refusal two that contradict each other draw.
        Task<(int Code, string Output)> Exec(string step, params string[] args) =>
            Processes.DotnetAsync(work, ["tool", "exec", $"Levee.Cli@{version}", "--add-source", feed, .. args], _steps.Next(step), Ct, environment);
        var probe = await Exec("every flag reaches new", "new", "Acme.Probe", "--surface", "both", "--no-jobs", "--composition", "--tool",
            "--output", "probe", "--package-source", feed, "--no-build", "--defaults");
        Assert.True(probe.Code == 0, probe.Output);
        Assert.Contains("not yet restored or built (--no-build)", probe.Output, StringComparison.Ordinal);
        var program = await File.ReadAllTextAsync(Path.Combine(work, "probe", "src", "Acme.Probe.Host", "Program.cs"), Ct);
        Assert.Contains("app.MapMcp(\"/mcp\");", program, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeOperations(", program, StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow", program + await File.ReadAllTextAsync(Path.Combine(work, "probe", "src", "Acme.Probe.Composition", "AcmeProbeComposition.cs"), Ct), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(work, "probe", "src", "Acme.Probe.Tool", "Acme.Probe.Tool.csproj")));
        Assert.Contains(feed, await File.ReadAllTextAsync(Path.Combine(work, "probe", "nuget.config"), Ct), StringComparison.Ordinal);
        var jobs = await Exec("--jobs and --no-jobs", "new", "Acme.Jobs", "--jobs", "--no-jobs");
        Assert.Contains("--jobs and --no-jobs say opposite things", jobs.Output, StringComparison.Ordinal);
        var ask = await Exec("--ask and --defaults", "new", "Acme.Ask", "--ask", "--defaults");
        Assert.Contains("--ask asks every question and --defaults asks none", ask.Output, StringComparison.Ordinal);

        // Pinned, with every choice of shape the default leaves out.
        var pinned = await Processes.DotnetAsync(work, ["tool", "exec", $"Levee.Cli@{version}", "--add-source", feed,
            "new", "Acme.Shaped", "--surface", "both", "--no-jobs", "--composition", "--tool", "--web", "Portal", "--package-source", feed], _steps.Next("pinned"), Ct, environment);
        Assert.True(pinned.Code == 0, pinned.Output);
        // Its web's packages installed before its first build, where Node.js and pnpm are, so that build holds its scripts to the rules.
        if (Dev.NodeProblem(Dev.NodeVersion()) is null && (Web.Vite.PackageManager.Runs("pnpm") || Web.Vite.PackageManager.Runs("corepack")))
        {
            Assert.True(File.Exists(Path.Combine(work, "Acme.Shaped", "pnpm-lock.yaml")), pinned.Output);
            Assert.DoesNotContain("LeveeWebScripts", pinned.Output, StringComparison.Ordinal);
        }

        // The quickstart, line by line as the page has it. Its first line is dnx's newest prerelease, run from the feed alone
        // (so no release outranks it) and given the feed for the app it writes; every other line runs as written.
        var said = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = work;
        foreach (var command in Quickstart.Commands(RepoRoot()))
        {
            var line = Quickstart.Line(command);
            if (command[0] == "cd")
            {
                at = Path.GetFullPath(Path.Combine(at, Assert.Single(command[1..])));
                continue;
            }
            string[] args = command switch
            {
                ["dnx", "levee.cli", "--prerelease", .. var rest] => ["tool", "exec", "--prerelease", "--source", feed, "levee.cli", .. rest, "--package-source", feed],
                ["dotnet", .. var rest] => rest,
                _ => throw new Xunit.Sdk.XunitException(
                    $"The quickstart's '{line}' isn't a dotnet or dnx levee.cli --prerelease command this test runs. Fix: write it as one, or move it out of the marked blocks."),
            };
            var ran = await Processes.DotnetAsync(at, args, _steps.Next(line), Ct, environment);
            Assert.True(ran.Code == 0, $"The quickstart's '{line}' failed in {at}:\n{ran.Output}");
            said[line] = ran.Output;
        }

        foreach (var (name, output) in new[] { ("Acme.Shaped", pinned.Output), ("Acme.Billing", said["dnx levee.cli --prerelease new Acme.Billing"]) })
        {
            var app = Path.Combine(work, name);
            Assert.Contains($"{name} is ready, built, its tool pinned at {version}.", output, StringComparison.Ordinal);
            Assert.Contains($"\"version\": \"{version}\"", await File.ReadAllTextAsync(Path.Combine(app, ".config", "dotnet-tools.json"), Ct), StringComparison.Ordinal);
            Assert.Contains($"""<PackageVersion Include="Levee" Version="{version}" />""", await File.ReadAllTextAsync(Path.Combine(app, "Directory.Packages.props"), Ct), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(app, "src", $"{name}.Host", "bin", "Debug", "net10.0", $"{name}.Host.dll")), output);
        }
        // The app's own dotnet levee is the tool that wrote it, and serves what the quickstart generated.
        Assert.Contains($"# Levee {version}: an agent's brief", said["dotnet levee brief"], StringComparison.Ordinal);
        Assert.Contains("notes.create", said["dotnet levee catalog"], StringComparison.Ordinal);

        // The shaped app holds to its published catalog, and its Host, composed by the Composition project and working no
        // queue, sends the scaffold's operation through the pipeline as the app's role (Docker), and its policy's tests pass.
        var shaped = Path.Combine(work, "Acme.Shaped");
        var brief = await Processes.DotnetAsync(shaped, ["levee", "brief"], _steps.Next("brief"), Ct, environment);
        Assert.True(brief.Code == 0, brief.Output);
        Assert.Contains($"# Levee {version}: an agent's brief", brief.Output, StringComparison.Ordinal);
        var diff = await Processes.DotnetAsync(shaped, ["levee", "diff", "--no-build"], _steps.Next("diff"), Ct, environment);
        Assert.True(diff.Code == 0, diff.Output);
        var results = Path.Combine(_dir, "results.xml");
        var tests = await Processes.DotnetAsync(shaped, [Path.Combine(shaped, "tests", "Acme.Shaped.PipelineTests", "bin", "Debug", "net10.0", "Acme.Shaped.PipelineTests.dll"),
            "-class", "Acme.Shaped.PipelineTests.Health.PingTests", "-class", "Acme.Shaped.PipelineTests.AccessPolicyTests", "-xml", results], _steps.Next("pipeline test"), Ct);
        Assert.True(tests.Code == 0, tests.Output);
        // The policy's own tests, where the Composition project holds it: working no queue, it restores no job, so none of a job's.
        Assert.Equal(Enumerable.Repeat("Pass", 6), XDocument.Load(results).Descendants("test").Select(t => (string?)t.Attribute("result")));
        // What the guide's pre-commit hook runs: the unit project alone, which runs its tests with no container.
        var unit = Path.Combine(_dir, "unit.trx");
        var hook = await Processes.DotnetAsync(shaped, ["test", Path.Combine("tests", "Acme.Shaped.UnitTests"), "--no-build", "--logger", $"trx;LogFileName={unit}"],
            _steps.Next("unit tests"), Ct, environment);
        Assert.True(hook.Code == 0, hook.Output);
        Assert.Equal("1", XDocument.Load(unit).Descendants().Single(e => e.Name.LocalName == "Counters").Attribute("passed")?.Value);
    }
}
