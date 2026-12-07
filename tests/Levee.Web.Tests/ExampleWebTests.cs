namespace Levee.Web.Tests;

/// <summary>
/// The docs' web (docs/Examples/Examples.Web), whose Razor the solution's build holds: its Vite build made as a publish
/// makes it, so the scripts the guide shows are held to the plugin's rules (LEVEE026, LEVEE028–034) too, and its component's
/// image is built; compiled first, so its events' declarations (ui/.levee/events.d.ts) are the ones its scripts type-check
/// against.
/// </summary>
public sealed class BuiltExample : IAsyncLifetime
{
    public string? Skipped { get; private set; }

    public string Output { get; private set; } = "";

    public int Exit { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (NodeRun.PnpmMissing is { } why)
        {
            Skipped = $"The docs' web's Vite build needs Node.js and pnpm: {why}.";
            return;
        }
        (Exit, Output) = await NodeRun.RunAsync("dotnet",
            ["msbuild", Repo.Path("docs", "Examples", "Examples.Web", "Examples.Web.csproj"), "-t:Build;LeveeWebBuildUi", "-restore", "-nologo", "-v:m"], Repo.Root, CancellationToken.None);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class ExampleWebTests(BuiltExample built) : IClassFixture<BuiltExample>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_docs_web_builds_with_Vite_breaking_none_of_the_plugins_rules()
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }

        Assert.True(built.Exit == 0, built.Output);
        Assert.DoesNotContain("LEVEE", built.Output, StringComparison.Ordinal);
        var manifest = File.ReadAllText(Repo.Path("docs", "Examples", "Examples.Web", "wwwroot", "dist", ".vite", "manifest.json"));
        Assert.Contains("src/elements/x-ago.ts", manifest, StringComparison.Ordinal);
        // The image beside the guide's component, built in each format the <Picture> it shows offers.
        var dist = Repo.Path("docs", "Examples", "Examples.Web", "wwwroot", "dist");
        using var images = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dist, ".vite", "images.json")));
        var notebook = images.RootElement.GetProperty("Examples.Web/Components/Notes/empty-notebook.png");
        Assert.Equal(["image/avif", "image/webp"], notebook.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("type").GetString()));
        Assert.True(File.Exists(Path.Combine(dist, notebook.GetProperty("src").GetString()!)));
    }

    [Fact]
    public async Task The_docs_webs_scripts_typecheck_against_the_runtime_its_build_copied_in()
    {
        if (built.Skipped is { } why)
        {
            Assert.Skip(why);
        }
        Assert.True(built.Exit == 0, built.Output);

        var (exit, output) = await NodeRun.RunAsync("node", ["node_modules/typescript/bin/tsc", "--noEmit", "-p", "tsconfig.json"],
            Repo.Path("docs", "Examples", "Examples.Web", "ui"), Ct);

        Assert.True(exit == 0, output);
    }
}
