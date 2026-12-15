using System.Reflection;
using System.Reflection.Emit;
using Levee.Web.Vite;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Web.Tests;

/// <summary>
/// A component's images: <see cref="Picture"/> renders one from the build's catalog (Vite's file as it is in Development),
/// a web outside Development starts only with every image its assemblies show built, and a web's build lists each image
/// beside a component with its size read from its header.
/// </summary>
public sealed class ImageTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Directory.CreateTempSubdirectory("levee-web-images-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly ComponentImage Hero = ComponentImage.FromBuild("App.Web/Components/hero #1.jpg", 1200, 800);

    private const string Catalog = """
        {
          "App.Web/Components/hero #1.jpg": {
            "width": 1200, "height": 800, "src": "assets/hero-1200-a.jpg", "type": "image/jpeg",
            "sources": [
              { "type": "image/avif", "srcset": [ { "file": "assets/hero _1-640-b.avif", "width": 640 }, { "file": "assets/hero-1200-c.avif", "width": 1200 } ] },
              { "type": "image/webp", "srcset": [ { "file": "assets/hero-640-d.webp", "width": 640 }, { "file": "assets/hero-1200-e.webp", "width": 1200 } ] }
            ]
          }
        }
        """;

    private Environment Built(string? catalog = Catalog, params string[] missing)
    {
        var dist = Path.Combine(_root, "wwwroot", "dist");
        if (Directory.Exists(dist))
        {
            Directory.Delete(dist, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        Directory.CreateDirectory(Path.Combine(dist, "assets"));
        if (catalog is not null)
        {
            File.WriteAllText(Path.Combine(dist, ".vite", "images.json"), catalog);
        }
        foreach (var file in new[] { "hero-1200-a.jpg", "hero _1-640-b.avif", "hero-1200-c.avif", "hero-640-d.webp", "hero-1200-e.webp" }.Except(missing))
        {
            File.WriteAllText(Path.Combine(dist, "assets", file), "");
        }
        return new Environment(_root, "Production");
    }

    [Fact]
    public async Task Under_a_mount_a_picture_is_fetched_beneath_it()
    {
        var html = await RenderAsync(Built(), new() { ["Image"] = Hero, ["Alt"] = "A hero" }, "/app");

        Assert.Contains("srcset=\"/app/dist/assets/hero%20_1-640-b.avif 640w, /app/dist/assets/hero-1200-c.avif 1200w\"", html, StringComparison.Ordinal);
        Assert.Contains("src=\"/app/dist/assets/hero-1200-a.jpg\"", html, StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync(Environment environment, Dictionary<string, object?> parameters, string? mount = null)
    {
        await using var services = new ServiceCollection()
            .AddSingleton<IWebHostEnvironment>(environment)
            .AddSingleton<ViteImages>()
            .AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(new Microsoft.AspNetCore.Http.HttpContextAccessor
            {
                HttpContext = mount is null ? null : new Microsoft.AspNetCore.Http.DefaultHttpContext { Request = { PathBase = mount } },
            })
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Picture>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    [Fact]
    public async Task A_picture_offers_each_format_at_each_width_and_its_fallback_with_its_size()
    {
        var html = await RenderAsync(Built(), new() { ["Image"] = Hero, ["Alt"] = "A hero", ["Sizes"] = "(min-width: 40rem) 20rem, 100vw", ["class"] = "w-80" });

        Assert.Equal(
            "<picture>"
            + "<source type=\"image/avif\" srcset=\"/dist/assets/hero%20_1-640-b.avif 640w, /dist/assets/hero-1200-c.avif 1200w\" sizes=\"(min-width: 40rem) 20rem, 100vw\" />"
            + "<source type=\"image/webp\" srcset=\"/dist/assets/hero-640-d.webp 640w, /dist/assets/hero-1200-e.webp 1200w\" sizes=\"(min-width: 40rem) 20rem, 100vw\" />"
            + "<img class=\"w-80\" src=\"/dist/assets/hero-1200-a.jpg\" width=\"1200\" height=\"800\" alt=\"A hero\" loading=\"lazy\" decoding=\"async\" />"
            + "</picture>", html);
    }

    [Fact]
    public async Task A_priority_picture_loads_eagerly_at_high_priority()
    {
        var html = await RenderAsync(Built(), new() { ["Image"] = Hero, ["Alt"] = "", ["Priority"] = true });

        Assert.Contains("alt=\"\" loading=\"eager\" decoding=\"sync\" fetchpriority=\"high\" />", html, StringComparison.Ordinal);
        Assert.Contains("sizes=\"100vw\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_development_a_picture_is_the_file_as_vite_serves_it_at_its_size()
    {
        var html = await RenderAsync(new Environment(_root, "Development"), new() { ["Image"] = Hero, ["Alt"] = "A hero" });

        Assert.Equal("<picture><img src=\"/_vite/@levee/images/App.Web/Components/hero%20%231.jpg\" width=\"1200\" height=\"800\" alt=\"A hero\" loading=\"lazy\" decoding=\"async\" /></picture>", html);
    }

    [Fact]
    public async Task A_picture_the_build_lacks_or_given_what_it_writes_or_no_alt_is_refused_with_the_fix()
    {
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RenderAsync(Built(), new() { ["Image"] = ComponentImage.FromBuild("App.Web/Components/gone.png", 10, 10), ["Alt"] = "" }));
        Assert.StartsWith("<Picture> is given App.Web/Components/gone.png, which isn't in the web's built images", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: publish the web again with dotnet publish", missing.Message, StringComparison.Ordinal);

        var written = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync(Built(), new() { ["Image"] = Hero, ["Alt"] = "", ["width"] = "40" }));
        Assert.Contains("is given width, which it writes itself", written.Message, StringComparison.Ordinal);

        var alt = await Assert.ThrowsAsync<InvalidOperationException>(() => RenderAsync(Built(), new() { ["Image"] = Hero }));
        Assert.Contains("is given no Alt. Fix: say what it shows", alt.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_starts_only_with_every_image_its_assemblies_show_built_and_deployed()
    {
        var shows = Showing("App.Web/Components/hero #1.jpg", "App.Shared/Brand/logo.svg");

        var problem = Assert.Single(ViteImages.Problems(Built(), [shows]));
        Assert.StartsWith("A component this web renders shows App.Shared/Brand/logo.svg, an image beside it, which isn't in the web's built images", problem, StringComparison.Ordinal);

        Assert.Contains("links assets/hero-640-d.webp, which isn't in", Assert.Single(ViteImages.Problems(Built(missing: "hero-640-d.webp"), [Showing("App.Web/Components/hero #1.jpg")])),
            StringComparison.Ordinal);
        Assert.Equal(2, ViteImages.Problems(Built(catalog: null), [shows]).Count);
        // A web with no images needs no catalog.
        Assert.Empty(ViteImages.Problems(Built(catalog: null), [Showing()]));
    }

    /// <summary>An assembly whose components show these images, as the generator marks it.</summary>
    private static AssemblyBuilder Showing(params string[] keys) =>
        AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"Shows{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run,
            [.. keys.Select(k => new CustomAttributeBuilder(typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!, [ViteImages.Metadata, k]))]);

    [Fact]
    public async Task A_webs_build_lists_each_image_beside_a_component_with_its_size_from_its_header()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "App.Web")).FullName;
        File.WriteAllText(Path.Combine(project, "App.Web.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.props")}" />
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Import Project="{Repo.Path("src", "Levee.Web", "build", "Levee.Web.targets")}" />
            </Project>
            """);
        var cards = Directory.CreateDirectory(Path.Combine(project, "Cards")).FullName;
        File.WriteAllText(Path.Combine(cards, "Card.razor"), "<p>A card</p>");
        File.WriteAllBytes(Path.Combine(cards, "wide.png"), Png(640, 480));
        File.WriteAllBytes(Path.Combine(cards, "turned.jpg"), Jpeg(800, 600, orientation: 6));
        File.WriteAllBytes(Path.Combine(cards, "plain.jpg"), Jpeg(300, 200, orientation: 1));
        File.WriteAllBytes(Path.Combine(cards, "lossless.webp"), WebPLossless(33, 17));
        File.WriteAllBytes(Path.Combine(cards, "spin.gif"), [.. "GIF89a"u8, 20, 0, 10, 0, 0, 0, 0]);
        File.WriteAllText(Path.Combine(cards, "box.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 0.5 600\"></svg>");
        File.WriteAllText(Path.Combine(cards, "half.svg"), "<svg width=\"100%\" viewBox=\"0 0 0.5 0.25\"></svg>");
        File.WriteAllText(Path.Combine(cards, "one.svg"), "<svg width=\"96px\" viewBox=\"0 0 48 24\"></svg>");
        // Beside no component: a page's own file, never the build's.
        var loose = Directory.CreateDirectory(Path.Combine(project, "Loose")).FullName;
        File.WriteAllBytes(Path.Combine(loose, "stray.png"), Png(1, 1));
        // _Imports.razor makes no folder a component's.
        var imports = Directory.CreateDirectory(Path.Combine(project, "Shared")).FullName;
        File.WriteAllText(Path.Combine(imports, "_Imports.razor"), "@using System");
        File.WriteAllBytes(Path.Combine(imports, "also.png"), Png(1, 1));

        var (exit, output) = await NodeRun.RunAsync("dotnet", ["msbuild", "App.Web.csproj", "-restore", "-t:_LeveeWebImages", "-nologo", "-v:m"], project, Ct);

        Assert.True(exit == 0, output);
        Assert.Equal(
            "Cards/box.svg|1|1200\nCards/half.svg|300|150\nCards/lossless.webp|33|17\nCards/one.svg|96|48\nCards/plain.jpg|300|200\nCards/spin.gif|20|10\nCards/turned.jpg|600|800\nCards/wide.png|640|480\n",
            File.ReadAllText(Path.Combine(project, "obj", "Debug", "net10.0", "levee-images.txt")));

        File.WriteAllText(Path.Combine(cards, "broken.png"), "not an image");
        (exit, output) = await NodeRun.RunAsync("dotnet", ["msbuild", "App.Web.csproj", "-t:_LeveeWebImages", "-nologo", "-v:m"], project, Ct);

        Assert.NotEqual(0, exit);
        Assert.Contains("broken.png is beside a component, so it's built as the component's image, but its size can't be read from it", output, StringComparison.Ordinal);
    }

    private static byte[] Png(int width, int height) =>
        [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, .. Big(width), .. Big(height), 8, 2, 0, 0, 0];

    /// <summary>A JPEG's markers up to its frame: an EXIF block with its orientation, then SOF0 with its stored size.</summary>
    private static byte[] Jpeg(int width, int height, int orientation)
    {
        byte[] tiff = [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];
        var exif = (byte[])[.. "Exif"u8, 0, 0, .. tiff];
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)((exif.Length + 2) >> 8), (byte)(exif.Length + 2), .. exif,
            0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];
    }

    private static byte[] WebPLossless(int width, int height)
    {
        var bits = (width - 1) | (height - 1) << 14;
        return [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. "VP8L"u8, 0, 0, 0, 0, 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0, 0, 0];
    }

    private static byte[] Big(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private sealed class Environment(string root, string name) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "App.Web";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = name;
    }
}
