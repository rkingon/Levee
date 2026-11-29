using Levee.Web.Vite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.FileProviders;

namespace Levee.Web.Tests;

public sealed class ViteTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-web-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Manifest = """
        {
          "src/main.ts": { "file": "assets/main-1.js", "isEntry": true, "imports": ["_shared-2.js"], "css": ["assets/main-3.css"],
            "dynamicImports": ["src/elements/x-money.ts"] },
          "_shared-2.js": { "file": "assets/shared-2.js" },
          "src/elements/x-money.ts": { "file": "assets/x-money-4.js", "isDynamicEntry": true, "imports": ["src/main.ts"] },
          "src/main.css": { "file": "assets/main-5.css", "isEntry": true }
        }
        """;

    private Environment Built(string manifest = Manifest, params string[] files)
    {
        var dist = Path.Combine(_root, "wwwroot", "dist");
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        Directory.CreateDirectory(Path.Combine(dist, "assets"));
        File.WriteAllText(Path.Combine(dist, ".vite", "manifest.json"), manifest);
        foreach (var file in files.Length > 0 ? files : ["assets/main-1.js", "assets/shared-2.js", "assets/main-3.css", "assets/x-money-4.js", "assets/main-5.css"])
        {
            File.WriteAllText(Path.Combine(dist, file), "");
        }
        return new Environment(_root);
    }

    [Fact]
    public void An_entry_links_its_script_its_styles_and_its_static_imports_never_an_elements_chunk()
    {
        var manifest = new ViteManifest(Built());

        var script = manifest.Entry("src/main.ts");

        Assert.Equal("/dist/assets/main-1.js", script.File);
        Assert.Equal(["/dist/assets/main-3.css"], script.Styles);
        Assert.Equal(["/dist/assets/shared-2.js"], script.Preloads);
        Assert.Equal("/dist/assets/main-5.css", manifest.Entry("src/main.css").File);
    }

    [Fact]
    public void A_whole_build_has_no_problems()
    {
        Assert.Empty(ViteManifest.Problems(Built()));
    }

    [Fact]
    public void A_missing_manifest_an_entry_left_out_and_a_file_not_deployed_are_each_said_with_the_fix()
    {
        Assert.Contains("has no Vite manifest at", Assert.Single(ViteManifest.Problems(new Environment(_root))), StringComparison.Ordinal);

        var problems = ViteManifest.Problems(Built("""{ "src/main.ts": { "file": "assets/main-1.js" } }""", "assets/other.js"));

        Assert.Contains(problems, p => p.Contains("has no src/main.css, an entry <ViteAssets> links on every page. Fix:", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("links assets/main-1.js, which isn't in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_web_outside_development_starts_only_with_the_build_its_pages_link()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = _root });
        builder.WebHost.UseTestServer();
        builder.Services.AddLeveeWeb();
        await using var app = builder.Build();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("This web has no Vite manifest at", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: publish it with dotnet publish", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_in_development_under_a_test_server_starts_no_vite()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = _root });
        builder.WebHost.UseTestServer();
        builder.Services.AddLeveeWeb(o => o.Ui = "nowhere");
        await using var app = builder.Build();

        // No ui/package.json, no node: a dev server that tried would refuse to start.
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("v22.17.0", true)]
    [InlineData("v22.12.0", true)]
    [InlineData("v22.11.0", false)]
    [InlineData("v20.19.1", true)]
    [InlineData("v20.18.0", false)]
    [InlineData("v21.7.0", false)]
    [InlineData("v24.0.0", true)]
    [InlineData("v18.20.0", false)]
    public void Node_is_one_vite_runs_on(string answer, bool supported)
    {
        Assert.Equal(supported, Node.Supports(Node.Parse(answer)!));
    }

    [Theory]
    [InlineData("pnpm-lock.yaml", "pnpm", "install --frozen-lockfile")]
    [InlineData("yarn.lock", "yarn", "install --frozen-lockfile")]
    [InlineData("package-lock.json", "npm", "ci")]
    [InlineData(null, "npm", "install")]
    public void The_lockfile_says_which_package_manager_installs(string? lockfile, string manager, string install)
    {
        if (lockfile is not null)
        {
            File.WriteAllText(Path.Combine(_root, lockfile), "");
        }

        var found = PackageManager.Of(_root);

        Assert.Equal(manager, found.Name);
        Assert.Equal(install, string.Join(' ', found.Install));
    }

    private sealed class Environment(string root) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "App.Web";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Production";
    }
}
