using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee new</c> writes, built and tested as the app builds and tests it: on Levee's packages packed from this
/// build, under the scaffold's own warnings as errors. Its pipeline test sends the scaffold's operation through the Host's own
/// composition on Levee.Testing's Postgres, as the app's role (Docker).
/// </summary>
[Collection(ScaffoldBuilds.Name)]
public sealed class ScaffoldPipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-new-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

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

    private static async Task<(int Code, string Output)> Dotnet(string workingDirectory, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workingDirectory };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await errors);
    }

    [Fact]
    public async Task The_scaffold_builds_on_Levees_packages_and_its_pipeline_test_passes()
    {
        var scaffolded = global::Levee.Cli.Cli.Version;
        // A version no restore has seen, so neither cache holds a stale build of it.
        var version = $"{scaffolded}.scaffold.{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(1000):000}";
        var packages = Path.Combine(_dir, "packages");
        var pack = await Dotnet(RepoRoot(), "pack", "Levee.slnx", "-c", Configuration, "--no-build", $"-p:Version={version}", "-o", packages, "-nologo", "-v:q");
        Assert.True(pack.Code == 0, pack.Output);

        using var said = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--package-source", packages], said, said, _dir));
        var app = Path.Combine(_dir, "Acme.Billing");
        var props = Path.Combine(app, "Directory.Packages.props");
        await File.WriteAllTextAsync(props, (await File.ReadAllTextAsync(props, TestContext.Current.CancellationToken))
            .Replace($"Version=\"{scaffolded}\"", $"Version=\"{version}\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        // Restored into the run's own folder, everything else found where the machine's restores already put it.
        var config = Path.Combine(app, "nuget.config");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await File.WriteAllTextAsync(config, (await File.ReadAllTextAsync(config, TestContext.Current.CancellationToken)).Replace("<packageSources>", $"""
            <config><add key="globalPackagesFolder" value="{Path.Combine(_dir, "restored")}" /></config>
              <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """, StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var build = await Dotnet(app, "build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false");
        Assert.True(build.Code == 0, build.Output);

        var tests = await Dotnet(app, Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.Health.PingTests");
        Assert.True(tests.Code == 0, tests.Output);
        Assert.Contains("Total: 1, Errors: 0, Failed: 0, Skipped: 0", tests.Output, StringComparison.Ordinal);
    }
}

/// <summary>Tests that build Levee's own projects, or pack them, run one at a time: each reads and writes their outputs.</summary>
[CollectionDefinition(Name)]
public sealed class ScaffoldBuilds
{
    public const string Name = "Scaffold builds";
}
