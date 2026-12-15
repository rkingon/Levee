using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.TestHost;

namespace Levee.Web.Tests;

/// <summary>
/// Two webs in one process, as a test project that references both runs them: each starts outside Development held to the
/// images its own assembly and its root component's show, with what they reference, and never to the other's, which the
/// process's entry assembly (this one, referencing both) would hold it to.
/// </summary>
public sealed class TwoWebsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Banner = "Levee.Web.Pictured/Components/banner.svg";

    private readonly string _root = Directory.CreateTempSubdirectory("levee-two-webs-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Starts a web named <paramref name="web"/>, rooted at <typeparamref name="TApp"/>, in Production; null when it started, else why it refused.</summary>
    private async Task<string?> StartAsync<TApp>(string web, bool banner = false) where TApp : IComponent
    {
        var dist = Path.Combine(_root, web, "wwwroot", "dist");
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        Directory.CreateDirectory(Path.Combine(dist, "assets"));
        File.WriteAllText(Path.Combine(dist, ".vite", "manifest.json"), """
            {
              "src/main.ts": { "file": "assets/main-1.js", "isEntry": true },
              "src/main.css": { "file": "assets/main-2.css", "isEntry": true }
            }
            """);
        File.WriteAllText(Path.Combine(dist, "assets", "main-1.js"), "");
        File.WriteAllText(Path.Combine(dist, "assets", "main-2.css"), "");
        if (banner)
        {
            File.WriteAllText(Path.Combine(dist, ".vite", "images.json"), $$"""{ "{{Banner}}": { "src": "assets/banner-1.svg", "type": "image/svg+xml" } }""");
            File.WriteAllText(Path.Combine(dist, "assets", "banner-1.svg"), "");
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = web, EnvironmentName = "Production", ContentRootPath = Path.Combine(_root, web) });
        builder.WebHost.UseTestServer();
        builder.Services.AddAppSignIn();
        builder.Services.AddLeveeWeb();
        await using var app = builder.Build();
        app.MapLeveeWeb<TApp>();
        try
        {
            await app.StartAsync(Ct);
            await app.StopAsync(Ct);
            return null;
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }
    }

    [Fact]
    public async Task A_web_whose_assemblies_show_no_image_starts_though_another_web_in_the_process_shows_one()
    {
        Assert.Null(await StartAsync<WebSample.Components.App>("Levee.Web.Sample"));
    }

    [Fact]
    public async Task A_web_starts_only_with_the_images_its_own_components_show()
    {
        Assert.Contains($"shows {Banner}, an image beside it, which isn't in the web's built images", await StartAsync<Pictured.Components.App>("Levee.Web.Pictured"),
            StringComparison.Ordinal);
        Assert.Null(await StartAsync<Pictured.Components.App>("Levee.Web.Pictured", banner: true));
    }

    [Fact]
    public async Task A_web_is_held_to_its_root_components_images_where_another_project_holds_it()
    {
        Assert.Contains(Banner, await StartAsync<Pictured.Components.App>("Levee.Web.Sample"), StringComparison.Ordinal);
    }

    /// <summary>A web whose application is named for no assembly is the process that runs it: this one, which references Pictured.</summary>
    [Fact]
    public async Task A_web_named_for_no_assembly_is_held_to_the_process_it_runs_as()
    {
        Assert.Contains(Banner, await StartAsync<WebSample.Components.App>("Acme.Portal"), StringComparison.Ordinal);
    }

    /// <summary>The hosting web references the web whose component shows it (a shared Web project), its root component elsewhere.</summary>
    [Fact]
    public async Task A_web_is_held_to_the_images_of_the_webs_it_references()
    {
        Assert.Contains(Banner, await StartAsync<WebSample.Components.App>("Levee.Web.Tests"), StringComparison.Ordinal);
    }
}
