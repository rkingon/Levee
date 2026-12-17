namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee diagram --diff REF</c> on an app in a repository of its own, built as an app builds it (Levee's projects
/// for its packages): the base is built in a checkout of its own, compared with the working tree's uncommitted change, and
/// that checkout is gone after, whatever happened, while every other checkout of the repository and the change are kept.
/// </summary>
[Collection(nameof(LeveeProjectsBuilt))]
public sealed class DiagramDiffGitTests : IDisposable
{
    // Its real path: MSBuild resolves the app's absolute references to Levee's projects across a linked temp folder (macOS's /var) one way, and relative paths another.
    private readonly string _dir = ScaffoldAdapterTests.Real(Directory.CreateTempSubdirectory("levee-diagram-diff-").FullName);

    private string Repo => Path.Combine(_dir, "app");

    private string Host => Path.Combine(Repo, "src", "App.Host", "App.Host.csproj");

    // Two builds of the Host, Levee's projects included, and a checkout.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(12);

    // Its builds write Levee's projects' outputs, which the scaffold tests' pack reads.
    private static readonly TimeSpan PackLimit = TimeSpan.FromMinutes(4);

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

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Repo, path))!);
        File.WriteAllText(Path.Combine(Repo, path), text);
    }

    private Task<string> Git(params string[] args) => CliTests.Git(Repo, ["-c", "user.name=t", "-c", "user.email=t@example.com", .. args]);

    /// <summary>A port and its one adapter, a Host composing them, committed.</summary>
    private async Task AppAsync()
    {
        await LeveePackages.PackedAsync(PackLimit, TestContext.Current.CancellationToken);
        var levee = RepoRoot();
        Directory.CreateDirectory(Repo);
        File.Copy(Path.Combine(levee, "global.json"), Path.Combine(Repo, "global.json"));
        Write("Directory.Build.props", $"""<Project><Import Project="{levee}/tests/Directory.Build.props" /></Project>""");
        Write("Directory.Build.targets", $"""<Project><Import Project="{levee}/tests/Directory.Build.targets" /></Project>""");
        Write("Directory.Packages.props", $"""<Project><Import Project="{levee}/Directory.Packages.props" /></Project>""");
        Write(".editorconfig", NewApp.Templates("App", global::Levee.Cli.Cli.Version, packageSource: null)[".editorconfig"]);
        Write(".gitignore", "bin/\nobj/\n");
        Write("App.slnx", """
            <Solution>
              <Project Path="src/App.Application/App.Application.csproj" />
              <Project Path="src/App.Adapters/App.Adapters.csproj" />
              <Project Path="src/App.Host/App.Host.csproj" />
            </Solution>
            """);
        Write("src/App.Application/App.Application.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>Application</LeveeRole></PropertyGroup>
              <ItemGroup><ProjectReference Include="{levee}/src/Levee/Levee.csproj" /></ItemGroup>
            </Project>
            """);
        Write("src/App.Application/Ports.cs", """
            using Levee;

            namespace App.Application;

            [Port(SelectedBy = "Providers:Rates")]
            public interface IRates
            {
                Task<Result<decimal>> RateAsync(CancellationToken ct);
            }
            """);
        Write("src/App.Adapters/App.Adapters.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>Adapter</LeveeRole></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../App.Application/App.Application.csproj" />
                <ProjectReference Include="{levee}/src/Levee.Http/Levee.Http.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("src/App.Adapters/Rates.cs", """
            using App.Application;
            using Levee;

            namespace App.Adapters;

            [Adapter("fixed")]
            internal sealed class FixedRates : IRates
            {
                public Task<Result<decimal>> RateAsync(CancellationToken ct) => Task.FromResult<Result<decimal>>(0.05m);
            }
            """);
        // Each side is built from its own Host's directory, so the SDK its checkout's global.json names builds it.
        Write("src/App.Host/App.Host.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup>
              <ItemGroup><ProjectReference Include="../App.Adapters/App.Adapters.csproj" /></ItemGroup>
              <Target Name="BuiltFromItsDirectory" BeforeTargets="Build" Condition="'$(MSBuildStartupDirectory)' != '$(MSBuildProjectDirectory)'">
                <Error Text="Built from $(MSBuildStartupDirectory), not $(MSBuildProjectDirectory)." />
              </Target>
            </Project>
            """);
        Write("src/App.Host/Program.cs", """
            using Levee.Generated;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddLeveeOperations(builder.Configuration, options => { });
            await builder.Build().RunAsync();

            """);
        await Git("init", "--quiet");
        await Git("add", ".");
        await Git("commit", "--quiet", "-m", "base");
    }

    /// <summary>A second port, its adapter beside the first's, left uncommitted.</summary>
    private void Change()
    {
        Write("src/App.Application/Clock.cs", """
            using Levee;

            namespace App.Application;

            [Port(SelectedBy = "Providers:Clock")]
            public interface IClock
            {
                Task<Result<DateTimeOffset>> NowAsync(CancellationToken ct);
            }
            """);
        Write("src/App.Adapters/Clock.cs", """
            using App.Application;
            using Levee;

            namespace App.Adapters;

            [Adapter("system")]
            internal sealed class SystemClock : IClock
            {
                public Task<Result<DateTimeOffset>> NowAsync(CancellationToken ct) => Task.FromResult<Result<DateTimeOffset>>(DateTimeOffset.UnixEpoch);
            }
            """);
    }

    // In process, run from outside the app, so neither side's build leans on the caller's directory.
    private async Task<(int Code, string Output, string Error)> DiffAsync(string reference)
    {
        var ct = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Limit);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(["diagram", Host, "--diff", reference], output, error, _dir, ct: deadline.Token);
        return (code, output.ToString(), error.ToString());
    }

    private async Task<IReadOnlyList<string>> WorktreesAsync() =>
        [.. (await Git("worktree", "list", "--porcelain")).ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith("worktree ", StringComparison.Ordinal))];

    [Fact]
    public async Task The_working_trees_change_is_compared_with_the_ref_built_in_a_checkout_that_is_gone_after()
    {
        await AppAsync();
        Change();
        var before = await WorktreesAsync();

        var (code, output, error) = await DiffAsync("HEAD");

        Assert.True(code == 0, error);
        Assert.StartsWith("<!-- levee:diagram-diff -->\n### Architecture: `App.Host`\n\n`HEAD (", output, StringComparison.Ordinal);
        Assert.Contains("→ `the working tree`: 1 added, 0 removed, ", output, StringComparison.Ordinal);
        Assert.Contains("\n#### Ports\n\n- added `App.Application.IClock` in `App.Application`: adapters `system` in `App.Adapters` (`", output, StringComparison.Ordinal);
        Assert.DoesNotContain("IRates", output, StringComparison.Ordinal);
        Assert.Equal(before, await WorktreesAsync());
    }

    [Fact]
    public async Task A_base_that_doesnt_build_fails_the_command_and_leaves_every_other_checkout_and_the_change_as_they_were()
    {
        await AppAsync();
        Write("src/App.Adapters/Broken.cs", "namespace App.Adapters; internal static class Broken { public const int Value = \"not a number\"; }\n");
        await Git("add", ".");
        await Git("commit", "--quiet", "-m", "broken");
        File.Delete(Path.Combine(Repo, "src", "App.Adapters", "Broken.cs"));
        await Git("commit", "--quiet", "-am", "fixed");
        await Git("worktree", "add", "--quiet", "--detach", Path.Combine(_dir, "other"), "HEAD");
        Change();
        var before = await WorktreesAsync();

        var (code, output, error) = await DiffAsync("HEAD~1");

        Assert.Equal(1, code);
        Assert.Empty(output);
        // The base's build: the working tree's has no Broken.cs.
        Assert.StartsWith("Building App.Host.csproj failed:", error, StringComparison.Ordinal);
        Assert.Contains("Broken.cs", error, StringComparison.Ordinal);
        Assert.Contains("CS0029", error, StringComparison.Ordinal);
        Assert.Equal(before, await WorktreesAsync());
        Assert.True(Directory.Exists(Path.Combine(_dir, "other", "src")));
        Assert.True(File.Exists(Path.Combine(Repo, "src", "App.Application", "Clock.cs")));
    }
}
