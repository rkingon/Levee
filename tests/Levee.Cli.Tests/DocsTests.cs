namespace Levee.Cli.Tests;

/// <summary>
/// What the tool and the analyzers link is the docs of the version they are, as Directory.Build.props names it from the
/// version a build is given: the site keeps each release's at /v/&lt;version&gt;/.
/// </summary>
public sealed class DocsTests
{
    [Theory]
    [InlineData("0.0.1-alpha.5", "https://rkingon.github.io/Levee/v/0.0.1-alpha.5/")]
    [InlineData("0.0.1-alpha.4.2", "https://rkingon.github.io/Levee/v/0.0.1-alpha.4.2/")]
    [InlineData("0.1.0", "https://rkingon.github.io/Levee/v/0.1.0/")]
    // A pre-release pack names its release, which 404s until tagged rather than being the release before's.
    [InlineData("0.0.1-alpha.5.dev.202611281714", "https://rkingon.github.io/Levee/v/0.0.1-alpha.5/")]
    [InlineData("0.0.1-alpha.5.dev.202611281714+0123abc", "https://rkingon.github.io/Levee/v/0.0.1-alpha.5/")]
    // The site names a tree without build metadata, as NuGet names the package.
    [InlineData("1.0.0+build.5", "https://rkingon.github.io/Levee/v/1.0.0/")]
    // Only the local default is no release: a tag may be named -dev.
    [InlineData("1.0.0-dev", "https://rkingon.github.io/Levee/v/1.0.0-dev/")]
    [InlineData("0.0.1-dev", "https://rkingon.github.io/Levee/")]
    public async Task A_version_names_its_own_docs(string version, string docs)
    {
        Assert.Equal(docs, await LeveeDocs(version));
    }

    [Fact]
    public async Task The_tool_names_the_docs_of_the_version_it_was_built_at()
    {
        Assert.Equal(await LeveeDocs(Levee.Cli.Cli.Version), Brief.Site);
    }

    private static async Task<string> LeveeDocs(string version)
    {
        var project = Path.Combine(BriefTests.Repo, "src", "Levee.Cli", "Levee.Cli.csproj");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-getProperty:LeveeDocs", $"-p:Version={version}"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, await errors);
        return (await output).Trim();
    }
}
