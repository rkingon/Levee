using System.Xml.Linq;

namespace Levee.Cli.Tests;

/// <summary>
/// The quickstart's one line, as a person or an agent runs it: <c>dotnet tool exec</c> (<c>dnx</c>) runs the tool from a
/// feed without installing it, and <c>new</c> writes the app, pins the version that ran, restores it and builds it. Both
/// forms the docs give, pinned (<c>Levee.Cli@version</c>) and the newest prerelease, on Levee's packages packed from this
/// build at a version no restore has seen.
/// </summary>
[Collection(ScaffoldBuilds.Name)]
public sealed class ScaffoldOneLineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-one-line-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    // Each within its own time, together under the test's: a hang fails with what was said, not a stuck job.
    private static readonly TimeSpan Pack = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Line = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Run = TimeSpan.FromMinutes(5);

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

    [Fact(Timeout = 60 * 60_000)]
    public async Task The_one_line_writes_restores_and_builds_an_app_pinned_to_the_version_that_ran_named_or_newest()
    {
        var version = $"0.0.0-oneline-{Guid.NewGuid():N}";
        var feed = Path.Combine(_dir, "feed");
        string[] quiet = ["-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"];
        var packages = await Processes.DotnetAsync(RepoRoot(), ["pack", "Levee.slnx", "-c", Configuration, "--no-build", $"-p:Version={version}", "-o", feed, .. quiet], Pack, Ct);
        Assert.True(packages.Code == 0, packages.Output);
        // The tool built again at this version, apart from the repo's outputs: the version it pins is the one its own build
        // says, which a pack of this build without building it wouldn't change.
        var tool = await Processes.DotnetAsync(RepoRoot(), ["pack", Path.Combine("src", "Levee.Cli", "Levee.Cli.csproj"), "-c", Configuration, $"-p:Version={version}",
            "--artifacts-path", Path.Combine(_dir, "artifacts"), "-o", feed, .. quiet], Pack, Ct);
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

        // Pinned, with every choice of shape the default leaves out.
        var pinned = await Processes.DotnetAsync(work, ["tool", "exec", $"Levee.Cli@{version}", "--add-source", feed,
            "new", "Acme.Billing", "--surface", "both", "--no-jobs", "--composition", "--tool", "--package-source", feed], Line, Ct, environment);
        Assert.True(pinned.Code == 0, pinned.Output);
        // The newest prerelease, the docs' first line, with the default shape; from the feed alone, so no release outranks it.
        var newest = await Processes.DotnetAsync(work, ["tool", "exec", "--prerelease", "--source", feed, "levee.cli",
            "new", "Acme.Newest", "--package-source", feed], Line, Ct, environment);
        Assert.True(newest.Code == 0, newest.Output);

        foreach (var (name, said) in new[] { ("Acme.Billing", pinned.Output), ("Acme.Newest", newest.Output) })
        {
            var app = Path.Combine(work, name);
            Assert.Contains($"{name} is ready, built, its tool pinned at {version}.", said, StringComparison.Ordinal);
            Assert.Contains($"\"version\": \"{version}\"", await File.ReadAllTextAsync(Path.Combine(app, ".config", "dotnet-tools.json"), Ct), StringComparison.Ordinal);
            Assert.Contains($"""<PackageVersion Include="Levee" Version="{version}" />""", await File.ReadAllTextAsync(Path.Combine(app, "Directory.Packages.props"), Ct), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(app, "src", $"{name}.Host", "bin", "Debug", "net10.0", $"{name}.Host.dll")), said);
            // The app's own dotnet levee is the tool that wrote it.
            var brief = await Processes.DotnetAsync(app, ["levee", "brief"], Run, Ct, environment);
            Assert.True(brief.Code == 0, brief.Output);
            Assert.Contains($"# Levee {version}: an agent's brief", brief.Output, StringComparison.Ordinal);
        }

        // The shaped app holds to its published catalog, and its Host, composed by the Composition project and working no
        // queue, sends the scaffold's operation through the pipeline as the app's role (Docker).
        var billing = Path.Combine(work, "Acme.Billing");
        var diff = await Processes.DotnetAsync(billing, ["levee", "diff", "--no-build"], Run, Ct, environment);
        Assert.True(diff.Code == 0, diff.Output);
        var results = Path.Combine(_dir, "results.xml");
        var tests = await Processes.DotnetAsync(billing, [Path.Combine(billing, "tests", "Acme.Billing.Tests", "bin", "Debug", "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.Health.PingTests", "-xml", results], Run, Ct);
        Assert.True(tests.Code == 0, tests.Output);
        var ran = Assert.Single(XDocument.Load(results).Descendants("test"));
        Assert.Equal("Pass", (string?)ran.Attribute("result"));
    }
}
