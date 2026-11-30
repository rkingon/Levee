using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A project that references Levee.Web is held to its stack (LEVEE025-027): pages rendered on the server, statically; styles
/// Tailwind sees; every element's tag with its file and every file with its tag. One that doesn't is held to none of it.
/// </summary>
public sealed class WebRulesTests
{
    private static readonly string AspNetCore = Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly.Location)!;

    private static readonly MetadataReference[] Stack =
    [
        GeneratorTests.Levee,
        MetadataReference.CreateFromFile(typeof(global::Levee.Client.LeveeClient).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(global::Levee.Web.LeveeResults).Assembly.Location),
        .. Directory.GetFiles(AspNetCore, "Microsoft.AspNetCore*.dll").Concat(Directory.GetFiles(AspNetCore, "Microsoft.Extensions*.dll"))
            .Select(p => MetadataReference.CreateFromFile(p)),
    ];

    private const string Program = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Levee.Web;

        public static class Program
        {
            public static void Main(string[] args)
            {
                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddLeveeWeb();
                var app = builder.Build();
                app.Run();
            }
        }
        """;

    private static Task<Probe.Output> Web(string source = Program, IReadOnlyDictionary<string, string>? files = null, bool levee = true, IReadOnlyDictionary<string, string>? properties = null) =>
        Probe.CompileAsync(new Probe.Settings("Web", Exe: true, AdditionalFiles: files, Properties: properties),
            levee ? source : source.Replace("using Levee.Web;", "", StringComparison.Ordinal).Replace("builder.Services.AddLeveeWeb();", "", StringComparison.Ordinal),
            "App.Web", levee ? Stack : [.. Stack.Where(r => !r.Display!.EndsWith("Levee.Web.dll", StringComparison.Ordinal))]);

    private static Dictionary<string, string> Files(params (string Path, string Text)[] files) =>
        files.ToDictionary(f => $"/app/App.Web/{f.Path}", f => f.Text, StringComparer.Ordinal);

    private static IEnumerable<string> Messages(Probe.Output output, string id) =>
        output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(CultureInfo.InvariantCulture));

    private const string Layout = "<!DOCTYPE html>\n<html><head><ViteAssets /></head><body>@Body<levee-toasts></levee-toasts></body></html>";

    [Fact]
    public async Task A_static_web_with_its_elements_used_builds_clean()
    {
        var output = await Web(files: Files(
            ("Components/App.razor", Layout),
            ("Components/Pages/Home.razor", "@page \"/\"\n<x-money><input name=\"amount\" /></x-money>\n@* <x-gone> is commented out *@\n<svg><font-face></font-face></svg>"),
            ("ui/src/elements/x-money.ts", "export default class XMoney {}")));

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("builder.Services.AddRazorComponents().AddInteractiveServerComponents();", "AddInteractiveServerComponents()")]
    [InlineData("app.MapRazorComponents<App>().AddInteractiveServerRenderMode();", "AddInteractiveServerRenderMode()")]
    [InlineData("_ = Microsoft.AspNetCore.Components.Web.RenderMode.InteractiveAuto;", "RenderMode.InteractiveAuto")]
    [InlineData("_ = new Microsoft.AspNetCore.Components.Web.InteractiveServerRenderMode();", "new InteractiveServerRenderMode()")]
    public async Task An_interactive_render_mode_in_csharp_is_refused(string setup, string named)
    {
        var output = await Web(Program.Replace("app.Run();", setup + "\n        app.Run();", StringComparison.Ordinal)
            + "\npublic sealed class App : Microsoft.AspNetCore.Components.ComponentBase;");

        var message = Assert.Single(Messages(output, "LEVEE025"));
        Assert.StartsWith(named, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@page \"/\"\n@rendermode InteractiveServer\n<p>hi</p>", "Home.razor's @rendermode")]
    [InlineData("@page \"/\"\n<Counter @rendermode=\"InteractiveWebAssembly\" />", "Home.razor's @rendermode")]
    [InlineData("@page \"/\"\n<script src=\"_framework/blazor.web.js\"></script>", "Home.razor's blazor.web.js")]
    public async Task An_interactive_render_mode_in_markup_is_refused(string markup, string named)
    {
        var output = await Web(files: Files(("Components/Pages/Home.razor", markup)));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE025");
        Assert.StartsWith(named, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/Components/Pages/Home.razor", error.Location.GetLineSpan().Path);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData("@page \"/\"\n@attribute [StreamRendering]\n<p>hi</p>")]
    [InlineData("@page \"/\"\n@attribute [Microsoft.AspNetCore.Components.StreamRendering(true)]\n<p>hi</p>")]
    public async Task A_streamed_render_in_markup_is_refused(string markup)
    {
        var output = await Web(files: Files(("Components/Pages/Home.razor", markup)));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE025");
        Assert.StartsWith("Home.razor streams its render ([StreamRendering])", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public async Task A_streamed_render_in_csharp_is_refused()
    {
        var output = await Web(Program + """

            [Microsoft.AspNetCore.Components.StreamRendering]
            public sealed class Report : Microsoft.AspNetCore.Components.ComponentBase;
            """);

        Assert.StartsWith("Report streams its render ([StreamRendering])", Assert.Single(Messages(output, "LEVEE025")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_render_streaming_turned_off_builds_clean()
    {
        var output = await Web(Program + """

            [Microsoft.AspNetCore.Components.StreamRendering(false)]
            public sealed class Report : Microsoft.AspNetCore.Components.ComponentBase;
            """, Files(("Components/Pages/Home.razor", "@page \"/\"\n@attribute [StreamRendering(false)]\n<p>hi</p>")));

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("builder.Services.AddRazorPages();")]
    [InlineData("builder.Services.AddControllersWithViews();")]
    [InlineData("app.MapRazorPages();")]
    public async Task Razor_pages_and_mvc_views_are_refused(string setup)
    {
        var output = await Web(Program.Replace("app.Run();", setup + "\n        app.Run();", StringComparison.Ordinal));

        Assert.Contains("is a Razor Pages or MVC view in a Levee web", Assert.Single(Messages(output, "LEVEE025")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cshtml_view_is_refused()
    {
        var output = await Web(files: Files(("Pages/Index.cshtml", "@page\n<p>hi</p>")));

        Assert.StartsWith("Index.cshtml is a Razor Pages or MVC view", Assert.Single(Messages(output, "LEVEE025")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scoped_css_is_refused()
    {
        var output = await Web(files: Files(("Components/Pages/Home.razor", "@page \"/\"\n<p class=\"text-primary\">hi</p>"), ("Components/Pages/Home.razor.css", "p { color: red; }")));

        Assert.StartsWith("Home.razor.css is scoped CSS", Assert.Single(Messages(output, "LEVEE026")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tag_with_the_webs_prefix_and_no_element_file_is_refused()
    {
        var output = await Web(files: Files(
            ("Components/Pages/Home.razor", "@page \"/\"\n<x-money></x-money>\n<x-mony></x-mony>\n<levee-toast></levee-toast>"),
            ("ui/src/elements/x-money.ts", "export default class XMoney {}")));

        var messages = Messages(output, "LEVEE027").ToList();
        Assert.Equal(2, messages.Count);
        Assert.Contains(messages, m => m.StartsWith("<x-mony> is an element's tag (its prefix, x-, is this web's elements')", StringComparison.Ordinal)
            && m.Contains("add ui/src/elements/x-mony.ts (in the app's shared Web project when more than one web shows it), export default class XMony extends LeveeElement", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("<levee-toast> is an element's tag", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_declared_prefix_holds_tags_before_the_first_element()
    {
        var output = await Web(files: Files(("Components/Pages/Home.razor", "@page \"/\"\n<acme-money></acme-money>")),
            properties: new Dictionary<string, string> { ["LeveeElementPrefix"] = "acme" });

        Assert.StartsWith("<acme-money> is an element's tag", Assert.Single(Messages(output, "LEVEE027")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tag_of_another_prefix_is_no_web_element()
    {
        var output = await Web(files: Files(("Components/Pages/Home.razor", "@page \"/\"\n<sl-button></sl-button>")));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task An_element_file_no_markup_shows_is_refused()
    {
        var output = await Web(files: Files(
            ("Components/Pages/Home.razor", "@page \"/\"\n@* <x-chart></x-chart> *@"),
            ("ui/src/elements/x-chart.ts", "export default class XChart {}")));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE027");
        Assert.StartsWith("ui/src/elements/x-chart.ts is an element no markup shows", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/ui/src/elements/x-chart.ts", error.Location.GetLineSpan().Path);
    }

    /// <summary>A web of the app at /app, referencing the app's shared Web project, whose element files its build adds.</summary>
    private static Task<Probe.Output> SharedAppWeb(string project, params (string Path, string Text)[] files) =>
        Web(files: files.ToDictionary(f => $"/app/{f.Path}", f => f.Text, StringComparer.Ordinal),
            properties: new Dictionary<string, string> { ["ProjectDir"] = $"/app/{project}/" });

    [Fact]
    public async Task A_webs_tag_resolves_against_its_shared_projects_elements_and_its_own()
    {
        var output = await SharedAppWeb("App.Site",
            ("App.Site/Components/Pages/Home.razor", "@page \"/\"\n<acme-time><time></time></acme-time>\n<acme-count><input /></acme-count>"),
            ("App.Site/ui/src/elements/acme-count.ts", "export default class AcmeCount {}"),
            ("App.Web/ui/src/elements/acme-time.ts", "export default class AcmeTime {}"),
            ("App.Web/ui/src/elements/acme-chart.ts", "export default class AcmeChart {}"));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_webs_misspelled_tag_with_its_shared_projects_prefix_is_refused()
    {
        var output = await SharedAppWeb("App.Site",
            ("App.Site/Components/Pages/Home.razor", "@page \"/\"\n<acme-tme></acme-tme>"),
            ("App.Web/ui/src/elements/acme-time.ts", "export default class AcmeTime {}"));

        Assert.StartsWith("<acme-tme> is an element's tag (its prefix, acme-, is this web's elements')", Assert.Single(Messages(output, "LEVEE027")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_projects_element_a_web_beside_it_shows_is_used()
    {
        var output = await SharedAppWeb("App.Web",
            ("App.Web/Components/PageWide.razor", "<levee-toasts></levee-toasts>"),
            ("App.Web/ui/src/elements/acme-time.ts", "export default class AcmeTime {}"),
            ("App.Web/obj/Debug/net10.0/levee-webs.markup", "<p>Answered at <acme-time><time></time></acme-time></p>"));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_shared_projects_element_no_web_shows_is_refused_where_its_defined()
    {
        var output = await SharedAppWeb("App.Web",
            ("App.Web/Components/PageWide.razor", "<levee-toasts></levee-toasts>"),
            ("App.Web/ui/src/elements/acme-time.ts", "export default class AcmeTime {}"),
            ("App.Web/obj/Debug/net10.0/levee-webs.markup", "<p>@* <acme-time></acme-time> *@</p>"));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE027");
        Assert.StartsWith("ui/src/elements/acme-time.ts is an element no markup shows", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/ui/src/elements/acme-time.ts", error.Location.GetLineSpan().Path);
    }

    [Fact]
    public async Task A_project_without_LeveeWeb_is_held_to_none_of_it()
    {
        var output = await Web(Program.Replace("app.Run();", "builder.Services.AddRazorPages();\n        app.Run();", StringComparison.Ordinal),
            Files(("Components/Pages/Home.razor", "@page \"/\"\n@rendermode InteractiveServer\n<x-mony></x-mony>"), ("Components/Pages/Home.razor.css", "p {}"),
                ("ui/src/elements/x-money.ts", "")), levee: false);

        Assert.DoesNotContain(output.Ids, id => id is "LEVEE025" or "LEVEE026" or "LEVEE027");
    }

    [Fact]
    public void The_analyzer_knows_the_runtimes_layout_elements()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        var shipped = Directory.GetFiles(Path.Combine(dir.FullName, "src", "Levee.Web", "ui", "runtime", "elements"), "*.ts").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);

        var known = (System.Collections.Immutable.ImmutableArray<string>)typeof(WebAnalyzer)
            .GetField("LeveeTags", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

        Assert.Equal(shipped, known.Order(StringComparer.Ordinal));
    }
}
