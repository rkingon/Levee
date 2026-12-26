using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE035: in a project that references Levee.Web, htmx's requests, targets, triggers and swaps are written by its
/// components, to the typed URL the build writes for each fragment; a fragment's route is one that URL can be written for.
/// </summary>
public sealed class FragmentRulesTests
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

    internal const string Program = """
        public static class Program
        {
            public static void Main(string[] args) { }
        }
        """;

    private static readonly Dictionary<string, string> Project = new() { ["ProjectDir"] = "/app/App.Web/", ["RootNamespace"] = "App.Web" };

    /// <param name="razor">C# standing in for what Razor generates from the markup: compiled and analyzed, seen by no generator.</param>
    internal static Task<Probe.Output> Web(IReadOnlyDictionary<string, string>? files = null, string source = Program,
        IReadOnlyDictionary<string, string>? razor = null, bool levee = true, string role = "Web", IReadOnlyDictionary<string, string>? properties = null,
        params MetadataReference[] more) =>
        Probe.CompileAsync(new Probe.Settings(role, Exe: true, Properties: properties ?? Project, AdditionalFiles: files, Razor: razor, WarningsAsErrors: true),
            source, "App.Web", [.. levee ? Stack : Stack.Where(r => !r.Display!.EndsWith("Levee.Web.dll", StringComparison.Ordinal)), .. more]);

    internal static Dictionary<string, string> Files(params (string Path, string Text)[] files) =>
        files.ToDictionary(f => $"/app/App.Web/{f.Path}", f => f.Text, StringComparer.Ordinal);

    private static List<string> Messages(Probe.Output output) =>
        [.. output.Errors.Where(d => d.Id == "LEVEE035").Select(d => d.GetMessage(CultureInfo.InvariantCulture))];

    // --- markup ---

    [Theory]
    [InlineData("<div hx-get=\"/notes\"></div>", "Home.razor's <div> writes hx-get=\"/notes\" by hand")]
    [InlineData("<form hx-post=\"/@Tenant/notes\"></form>", "Home.razor's <form> writes hx-post=\"/@Tenant/notes\" by hand")]
    [InlineData("<button hx-delete='/notes/1'></button>", "Home.razor's <button> writes hx-delete='/notes/1' by hand")]
    [InlineData("<div data-hx-trigger=\"load\"></div>", "Home.razor's <div> writes data-hx-trigger=\"load\" by hand")]
    [InlineData("<div hx-select=\"#list\"></div>", "Home.razor's <div> writes hx-select=\"#list\" by hand")]
    [InlineData("<div hx-swap=\"morph\"></div>", "Home.razor's <div> writes hx-swap=\"morph\" by hand")]
    [InlineData("<div hx-target=\"#notes\"></div>", "Home.razor's <div> writes hx-target=\"#notes\" by hand")]
    [InlineData("<div hx-target=\"closest .row\"></div>", "Home.razor's <div> writes hx-target=\"closest .row\" by hand")]
    [InlineData("<div hx-target=\"closest sl-row\"></div>", "Home.razor's <div> writes hx-target=\"closest sl-row\" by hand")]
    [InlineData("<div hx-ext=\"sse\" sse-connect=\"/live\"></div>", "Home.razor's <div> writes sse-connect=\"/live\" by hand")]
    [InlineData("<ol sse-swap=\"item\"></ol>", "Home.razor's <ol> writes sse-swap=\"item\" by hand")]
    [InlineData("<HxRegion Get=\"@List.For()\" hx-swap=\"outerHTML\" />", "Home.razor's <HxRegion> writes hx-swap=\"outerHTML\" by hand")]
    public async Task Htmx_written_in_markup_is_refused_where_it_is(string markup, string says)
    {
        var output = await Web(Files(("Components/Pages/Home.razor", "@page \"/\"\n<p>Notes</p>\n" + markup)));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE035");
        Assert.StartsWith(says, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/Components/Pages/Home.razor", error.Location.GetLineSpan().Path);
        Assert.Equal(2, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    /// <summary>Where no fragment answers the URL, the request written still says which component sends it.</summary>
    [Theory]
    [InlineData("<div hx-get=\"/notes\"></div>", "Fix: let <HxRegion> write it, fetching <YourFragment> (marked [Fragment(\"/<your-route>\")], a GET)")]
    [InlineData("<div hx-get=\"/notes\" hx-trigger=\"load\"></div>", "Fix: let <HxRegion> write it")]
    [InlineData("<form hx-post=\"/@Tenant/notes\"></form>", "Fix: let <HxForm> write it, in place of the <form>, posting to <YourFragment> (marked [Fragment(\"/<your-route>\", Method = FragmentMethod.Post)])")]
    [InlineData("<button hx-delete='/notes/1'></button>", "Fix: let <HxButton> write it, in place of the <button>")]
    [InlineData("<a hx-post=\"/notes\"></a>", "Fix: let Levee.Web's components write it, posting to <YourFragment>")]
    [InlineData("<div hx-target=\"#notes\"></div>", "Fix: let Levee.Web's component for what the element does write it")]
    [InlineData("<a href=\"/orders?tab=billing\" hx-boost=\"true\" hx-swap=\"innerHTML show:none\">Billing</a>", "Fix: let <HxLink> write it, in place of the <a>: <HxLink Href=\"/<your-page>?<your-query>\">")]
    [InlineData("<a href=\"https://example.com/\" hx-target=\"#notes\">Elsewhere</a>", "Fix: let Levee.Web's component for what the element does write it")]
    [InlineData("<a href=\"/orders/../billing\" hx-swap=\"innerHTML\">Billing</a>", "Fix: let Levee.Web's component for what the element does write it")]
    [InlineData("<div hx-ext=\"sse\" sse-connect=\"/live\"></div>", "Fix: let <HxLive> open the page's one stream around what follows it: <HxLive Stream=\"/live\">")]
    [InlineData("<ol sse-swap=\"item\"></ol>", "public static readonly SseEvent <YourEvent> = new(\"item\")")]
    [InlineData("<HxRegion Get=\"@List.For()\" hx-swap=\"outerHTML\" />", "Fix: remove hx-swap=\"outerHTML\"; besides its URL, <HxRegion> takes")]
    public async Task Htmx_written_in_markup_is_told_the_component_that_sends_its_request(string markup, string fix)
    {
        var output = await Web(Files(("Components/Pages/Home.razor", "@page \"/\"\n<p>Notes</p>\n" + markup)));

        Assert.NotEmpty(Messages(output));
        Assert.All(Messages(output), m => Assert.Contains(fix, m, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<a href=\"/orders\" hx-boost=\"true\">Orders</a>")]
    [InlineData("<HxLink Href=\"/orders?tab=billing\" class=\"tab\">Billing</HxLink>")]
    public async Task A_link_htmx_boosts_as_it_does_and_the_component_that_keeps_its_place_build_clean(string markup)
    {
        var output = await Web(Files(("Components/Pages/Home.razor", "@page \"/\"\n" + markup)));

        Assert.Empty(Messages(output));
    }

    // --- a rendered region (LEVEE179) ---

    [Theory]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\"><p>Loading</p></HxRegion>", "@NoteList.For(Tenant)")]
    [InlineData("<HxRegion Rendered=\"@true\" Get=\"@(NoteList.For(Tenant))\">\n    <NoteList Tenant=\"@Tenant\" />\n</HxRegion>", "@(NoteList.For(Tenant))")]
    [InlineData("<Levee.Web.HxRegion Rendered=\"@(true)\" Get=\"@NoteList.For(Tenant)\"><HxRegion Get=\"@Tally.For(Tenant)\"><p>Counting</p></HxRegion></Levee.Web.HxRegion>", "@NoteList.For(Tenant)")]
    [InlineData("<HxRegion Rendered=\"true\">@Tenant</HxRegion>", "@<YourFragment>.For(<YourRouteValues>)")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\">@(Tenant)</HxRegion>", "@NoteList.For(Tenant)")]
    [InlineData("<HxRegion Rendered=@(true)>@(Tenant)</HxRegion>", "@<YourFragment>.For(<YourRouteValues>)")]
    [InlineData("@(\"@code {\")<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\">Loading</HxRegion>", "@NoteList.For(Tenant)")]
    [InlineData("<HxRegion Rendered=@(true) Get=@(NoteList.For(Tenant))>@(Tenant)</HxRegion>", "@(NoteList.For(Tenant))")]
    [InlineData("<HxRegion Get=\"@NoteList.For(\"acme\")\" Rendered=\"true\"><p>Loading</p></HxRegion>", "@NoteList.For(\"acme\")")]
    public async Task A_rendered_region_given_content_is_refused_where_its_rendered(string markup, string get)
    {
        var output = await Web(Files(("Components/Pages/Home.razor", "@page \"/\"\n<p>Notes</p>\n" + markup)));

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE179");
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith("Home.razor's <HxRegion> is given Rendered and content", message, StringComparison.Ordinal);
        Assert.Contains($"Fix: give it no content, <HxRegion Get=\"{get}\" Rendered=\"true\" />", message, StringComparison.Ordinal);
        Assert.Equal(2, error.Location.GetLineSpan().StartLinePosition.Line);
        Assert.StartsWith("Rendered", markup[(error.Location.SourceSpan.Start - "@page \"/\"\n<p>Notes</p>\n".Length)..], StringComparison.Ordinal);
    }

    /// <summary>What the markup doesn't prove is content beside a rendered fragment is the region's to refuse as it renders.</summary>
    [Theory]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\" />")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\">\n@code { private const string Example = \"(\"; }\n</HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\"></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\">\n    @* The list, rendered with the page. *@\n</HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"false\"><p>Loading</p></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"@(false)\"><p>Loading</p></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"@painted\"><p>Loading</p></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\"><p>Loading</p></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\" ChildContent=\"@body\" />")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\"><HxRegion Get=\"@Tally.For(Tenant)\" Rendered=\"true\" /><p>Loading</p></HxRegion>")]
    [InlineData("<HxRegion Get=\"@NoteList.For(Tenant)\" Rendered=\"true\"></HxRegion><HxRegion Get=\"@Tally.For(Tenant)\"><p>Counting</p></HxRegion>")]
    [InlineData("@(\"<HxRegion Rendered=\\\"true\\\">An example</HxRegion>\")")]
    [InlineData("@code { private const string Example = \"<HxRegion Rendered=\\\"true\\\">An example</HxRegion>\"; }")]
    [InlineData("@code {\n    // Ends nothing: }\n    private const string Example = \"<HxRegion Rendered=\\\"true\\\">An example</HxRegion>\";\n}")]
    [InlineData("@{ var example = \"<HxRegion Rendered='true'>An example</HxRegion>\"; }\n<pre>@example</pre>")]
    public async Task A_rendered_region_the_markup_doesnt_prove_was_given_content_builds_clean(string markup)
    {
        var output = await Web(Files(("Components/Pages/Home.razor", "@page \"/\"\n" + markup)));

        Assert.DoesNotContain(output.Errors, d => d.Id == "LEVEE179");
    }

    [Fact]
    public async Task Every_attribute_of_an_element_is_read_through_razors_expressions()
    {
        var output = await Web(Files(("Components/Pages/Home.razor",
            "@page \"/\"\n<input aria-invalid=\"@(Error is null ? \"false\" : \"true\")\" class=@Css hx-get=\"/a\" hx-trigger=\"keyup changed delay:300ms\" />\n@code { string? Error; string Css = \"\"; }")));

        Assert.Equal(["hx-get=\"/a\"", "hx-trigger=\"keyup changed delay:300ms\""],
            Messages(output).Select(m => m[(m.IndexOf("writes ", StringComparison.Ordinal) + 7)..m.IndexOf(" by hand", StringComparison.Ordinal)]));
    }

    [Fact]
    public async Task What_stays_the_markups_own_builds_clean()
    {
        var output = await Web(Files(
            ("Components/Pages/Home.razor", """
                @page "/"
                @* <div hx-get="/commented-out"></div> *@
                <!-- <div hx-post="/commented-out"></div> -->
                <x-row><button hx-target="closest x-row">Save</button></x-row>
                <HxLive Stream="/live">
                    <HxFeed Html="@Item" />
                    <div hx-target="this"></div>
                </HxLive>
                <p>sse-swap and hx-get, said in a sentence, are text.</p>
                <p>hx-get, said in a sentence, is text.</p>
                """),
            ("ui/src/elements/x-row.ts", "export default class XRow {}")));

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task An_attribute_named_in_a_string_is_markup_written_another_way()
    {
        var output = await Web(Files(("Components/Pages/Home.razor",
            "@page \"/\"\n<div @attributes=\"Wiring\"></div>\n@code {\n    Dictionary<string, object> Wiring = new() { [\"hx-get\"] = \"/notes\" };\n}")),
            source: Program + """

                public static class Wiring
                {
                    public static readonly string[] Names = ["hx-swap", "hx-ext", "HX-Trigger"];
                }
                """);

        var messages = Messages(output);
        Assert.Equal(2, messages.Count);
        Assert.Contains(messages, m => m.StartsWith("A string in Home.razor writes \"hx-get\" by hand", StringComparison.Ordinal));
        // HX-Trigger is a response header's name, which Levee.Web's HxTrigger writes; hx-ext is no request's.
        Assert.Contains(messages, m => m.StartsWith("A string in App.Web.cs writes \"hx-swap\" by hand", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_without_LeveeWeb_or_a_test_is_held_to_none_of_it()
    {
        var markup = Files(("Components/Pages/Home.razor", "@page \"/\"\n<div hx-get=\"/notes\" hx-swap=\"outerHTML\"></div>"));

        Assert.Empty(Messages(await Web(markup, levee: false)));
        Assert.Empty(Messages(await Web(markup, role: "PipelineTest")));
    }

    // --- fragments ---

    private const string ProductListMarkup = """
        @attribute [Fragment("/{team}/products/{day}")]
        @inject LeveeClient Platform

        <ul></ul>

        @code {
            [Parameter, EditorRequired] public string Team { get; set; } = "";

            [EditorRequired]
            [Parameter] public DateOnly Day { get; set; }

            [CascadingParameter] public HttpContext Http { get; set; } = null!;
        }
        """;

    /// <summary>The component as Razor generates it from <see cref="ProductListMarkup"/>, which no generator sees.</summary>
    private const string ProductList = """
        namespace App.Web.Components.Products
        {
            [global::Levee.Web.Fragment("/{team}/products/{day}")]
            public partial class ProductList : global::Microsoft.AspNetCore.Components.ComponentBase
            {
                [global::Microsoft.AspNetCore.Components.Parameter] public string Team { get; set; } = "";
                [global::Microsoft.AspNetCore.Components.Parameter] public global::System.DateOnly Day { get; set; }
            }
        }
        """;

    private const string UsesTheUrl = """
        public static class Program
        {
            public static void Main(string[] args) =>
                System.Console.WriteLine(App.Web.Components.Products.ProductList.For("acme", new System.DateOnly(2026, 11, 29)).Path);
        }
        """;

    [Fact]
    public async Task A_fragment_gets_its_url_typed_by_the_parameters_its_route_names()
    {
        var output = await Web(Files(("Components/Products/ProductList.razor", ProductListMarkup), ("Components/_Imports.razor", "@using Levee.Web\n@using Levee.Client\n@using Microsoft.AspNetCore.Http")),
            UsesTheUrl, new Dictionary<string, string> { ["/app/App.Web/obj/ProductList.razor.g.cs"] = ProductList });

        Assert.Empty(output.Errors);
        var url = output.Generated("App.Web.Components.Products.ProductList.Fragment.g.cs");
        Assert.Contains("namespace App.Web.Components.Products", url, StringComparison.Ordinal);
        Assert.Contains("using Levee.Client;", url, StringComparison.Ordinal);
        Assert.Contains("public static global::Levee.Web.FragmentUrl For(string team, DateOnly day) =>", url, StringComparison.Ordinal);
        Assert.Contains("global::Levee.Web.FragmentUrl.FromRoute(typeof(ProductList), \"/{team}/products/{day}\", global::Levee.Web.FragmentMethod.Get, team, day);", url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fragments_namespace_is_razors_its_own_namespace_or_its_imports()
    {
        var output = await Web(Files(
                ("Components/_Imports.razor", "@namespace Acme.Ui"),
                ("Components/Forms/SaveNote.razor", "@attribute [Levee.Web.Fragment(\"/{tenant}/notes\", Method = FragmentMethod.Post)]\n@code { [Parameter] public string Tenant { get; set; } = \"\"; }"),
                ("Pages/Retry.razor", "@namespace Acme.Pages\n@attribute [Fragment(\"/retry/{id:guid}\", Method = Levee.Web.FragmentMethod.Post)]\n@code { [Parameter] public System.Guid Id { get; set; } }")),
            source: """
                public static class Program
                {
                    public static void Main(string[] args) =>
                        System.Console.WriteLine(Acme.Ui.Forms.SaveNote.For("acme").Path + Acme.Pages.Retry.For(System.Guid.Empty).Path);
                }
                """,
            razor: new Dictionary<string, string>
            {
                ["/app/App.Web/obj/SaveNote.razor.g.cs"] = """
                    namespace Acme.Ui.Forms
                    {
                        [global::Levee.Web.Fragment("/{tenant}/notes", Method = global::Levee.Web.FragmentMethod.Post)]
                        public partial class SaveNote : global::Microsoft.AspNetCore.Components.ComponentBase
                        {
                            [global::Microsoft.AspNetCore.Components.Parameter] public string Tenant { get; set; } = "";
                        }
                    }
                    """,
                ["/app/App.Web/obj/Retry.razor.g.cs"] = """
                    namespace Acme.Pages
                    {
                        [global::Levee.Web.Fragment("/retry/{id:guid}", Method = global::Levee.Web.FragmentMethod.Post)]
                        public partial class Retry : global::Microsoft.AspNetCore.Components.ComponentBase
                        {
                            [global::Microsoft.AspNetCore.Components.Parameter] public global::System.Guid Id { get; set; }
                        }
                    }
                    """,
            });

        Assert.Empty(output.Errors);
        Assert.Contains("global::Levee.Web.FragmentMethod.Post, tenant);", output.Generated("Acme.Ui.Forms.SaveNote.Fragment.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fragment_declared_in_its_code_behind_is_read_from_its_symbols()
    {
        var output = await Web(Files(("Components/Orders.razor", "<ul></ul>")),
            source: UsesTheUrl.Replace("App.Web.Components.Products.ProductList.For(\"acme\", new System.DateOnly(2026, 11, 29))", "App.Web.Components.Orders.For(42)", StringComparison.Ordinal) + """

                namespace App.Web.Components
                {
                    [global::Levee.Web.Fragment("/orders/{page}")]
                    public partial class Orders
                    {
                        [global::Microsoft.AspNetCore.Components.Parameter] public int Page { get; set; }
                    }
                }
                """,
            razor: new Dictionary<string, string>
            {
                ["/app/App.Web/obj/Orders.razor.g.cs"] = "namespace App.Web.Components { public partial class Orders : global::Microsoft.AspNetCore.Components.ComponentBase { } }",
            });

        Assert.Empty(output.Errors);
        Assert.Contains("For(int page)", output.Generated("App.Web.Components.Orders.Fragment.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Parameter] public string Store { get; set; } = \"\";", "public string Store { get; set; } = \"\";",
        "ProductList's route names {team}, but the component declares no [Parameter] of that name. Fix: declare it on the component, by that name, as a type a route carries: [Parameter] public string Team { get; set; }")]
    [InlineData("public string Team { get; set; } = \"\";", "public string Team { get; set; } = \"\";",
        "ProductList's route names {team}, but its Team isn't a [Parameter].")]
    [InlineData("[Parameter] public IReadOnlyList<string> Team { get; set; } = [];", "public global::System.Collections.Generic.IReadOnlyList<string> Team { get; set; } = [];",
        "ProductList's route names {team}, but its [Parameter] Team is a IReadOnlyList<string>, which a route can't carry.")]
    [InlineData("[Parameter] public int? Team { get; set; }", "public int? Team { get; set; }",
        "ProductList's route names {team}, but its [Parameter] Team is a int?, which a route can't carry.")]
    public async Task A_route_value_with_no_parameter_a_route_carries_is_refused(string markup, string generated, string says)
    {
        var attribute = generated.Contains("Team", StringComparison.Ordinal) && markup.StartsWith('[') ? "[global::Microsoft.AspNetCore.Components.Parameter] " : "";
        var output = await Web(Files(("Components/ProductList.razor", "@attribute [Fragment(\"/{team}/products\")]\n@code {\n    " + markup + "\n}")),
            razor: new Dictionary<string, string>
            {
                ["/app/App.Web/obj/ProductList.razor.g.cs"] = $$"""
                    namespace App.Web.Components
                    {
                        [global::Levee.Web.Fragment("/{team}/products")]
                        public partial class ProductList : global::Microsoft.AspNetCore.Components.ComponentBase
                        {
                            {{attribute}}{{generated}}
                        }
                    }
                    """,
            });

        Assert.StartsWith(says, Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    private static Task<Probe.Output> Posted(string members, string method = ", Method = FragmentMethod.Post", string bases = "") =>
        Web(Files(("Components/SaveNote.razor", $"@attribute [Fragment(\"/{{tenant}}/notes\"{method})]\n<p>Saved</p>\n@code {{ [Parameter] public string Tenant {{ get; set; }} = \"\"; }}")),
            razor: new Dictionary<string, string>
            {
                ["/app/App.Web/obj/SaveNote.razor.g.cs"] = $$"""
                    #nullable enable
                    namespace App.Web.Components
                    {
                        using global::Microsoft.AspNetCore.Components;
                        using global::System.Collections.Generic;
                        public abstract class Footed : ComponentBase
                        {
                            {{bases}}
                        }
                        [global::Levee.Web.Fragment("/{tenant}/notes"{{method.Replace("FragmentMethod", "global::Levee.Web.FragmentMethod", StringComparison.Ordinal)}})]
                        public partial class SaveNote : Footed
                        {
                            [Parameter] public string Tenant { get; set; } = "";
                            {{members}}
                        }
                    }
                    """,
            });

    [Theory]
    [InlineData("[Parameter] public RenderFragment? ChildContent { get; set; }", "", "ChildContent", "RenderFragment?")]
    [InlineData("[Parameter(CaptureUnmatchedValues = true)] public IReadOnlyDictionary<string, object>? Attributes { get; set; }", "", "Attributes", "IReadOnlyDictionary<string, object>?")]
    [InlineData("[Parameter] public object? Value { get; set; }", "", "Value", "object?")]
    [InlineData("[Parameter] public List<int> Ranks { get; set; } = [];", "", "Ranks", "List<int>")]
    [InlineData("[Parameter] public int[,] Grid { get; set; } = new int[0, 0];", "", "Grid", "int[,]")]
    [InlineData("", "[Parameter] public RenderFragment? Footer { get; set; }", "Footer", "RenderFragment?")]
    [InlineData("", "[Parameter] public RenderFragment? tenant { get; set; }", "tenant", "RenderFragment?")]
    public async Task A_post_fragments_parameter_no_field_binds_is_refused(string members, string bases, string name, string type)
    {
        var output = await Posted(members, bases: bases);

        var error = Assert.Single(output.Errors);
        Assert.Equal("LEVEE158", error.Id);
        Assert.StartsWith($"SaveNote is a post fragment ([Fragment(\"/{{tenant}}/notes\", Method = FragmentMethod.Post)]) whose [Parameter] {name} is a {type}, which no field of a form binds",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains($"Fix: declare it as a type a field carries, [Parameter] public string? {name} {{ get; set; }}", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Parameter] public int? Count { get; set; }")]
    [InlineData("[Parameter] public IReadOnlyList<int?> Ranks { get; set; } = [];")]
    [InlineData("[Parameter] public IReadOnlyCollection<global::System.Guid> Owners { get; set; } = [];")]
    [InlineData("[Parameter] public IEnumerable<string> Tags { get; set; } = [];")]
    [InlineData("[Parameter] public global::System.DateOnly?[] Dues { get; set; } = [];")]
    [InlineData("[Parameter] public string? Note { get; set; }")]
    [InlineData("public RenderFragment? Footer { get; set; }")]
    [InlineData("[Parameter] public RenderFragment? Footer { get; }")]
    [InlineData("[CascadingParameter] public object? Shared { get; set; }")]
    public async Task A_post_fragments_fields_a_form_binds_build_clean(string members)
    {
        var output = await Posted(members);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_get_fragments_other_parameters_are_its_callers_to_give()
    {
        var output = await Posted("[Parameter] public RenderFragment? ChildContent { get; set; }", method: "", bases: "[Parameter] public object? Footer { get; set; }");

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("products", "its route doesn't start with /")]
    [InlineData("/{*rest}", "its segment {*rest} isn't a literal or a {name} segment")]
    [InlineData("/{team?}", "its segment {team?} isn't a literal or a {name} segment")]
    [InlineData("/p-{team}", "its segment p-{team} isn't a literal or a {name} segment")]
    [InlineData("/{team}/{Team}", "its route names {Team} twice")]
    [InlineData("/products//list", "its route has an empty segment")]
    public async Task A_route_the_build_cant_write_a_url_for_is_refused(string route, string problem)
    {
        var output = await Web(razor: new Dictionary<string, string>
        {
            ["/app/App.Web/obj/ProductList.razor.g.cs"] = $$"""
                namespace App.Web.Components
                {
                    [global::Levee.Web.Fragment("{{route}}")]
                    public partial class ProductList : global::Microsoft.AspNetCore.Components.ComponentBase
                    {
                        [global::Microsoft.AspNetCore.Components.Parameter] public string Team { get; set; } = "";
                    }
                }
                """,
        });

        Assert.StartsWith($"ProductList is marked [Fragment(\"{route}\")], but {problem}", Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fragment_that_isnt_a_component_or_is_generic_is_refused()
    {
        var output = await Web(source: Program + """

            [Levee.Web.Fragment("/a")]
            public sealed class NotAComponent;

            [Levee.Web.Fragment("/b")]
            public partial class Generic<T> : Microsoft.AspNetCore.Components.ComponentBase;
            """);

        var messages = Messages(output);
        Assert.Contains(messages, m => m.StartsWith("NotAComponent is marked [Fragment(\"/a\")], but it isn't a component", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Generic is marked [Fragment(\"/b\")], but it has type parameters", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_fragment_whose_parameters_the_build_couldnt_read_is_told_where_it_reads_them()
    {
        // Inherited from a base: declared on the component, as far as its symbols go, but not where the build reads markup.
        var output = await Web(source: Program + """

            public abstract class Paged : Microsoft.AspNetCore.Components.ComponentBase;

            [Levee.Web.Fragment("/")]
            public sealed class Root : Paged;
            """);

        Assert.StartsWith("Root is marked [Fragment(\"/\")], but the build couldn't read the [Parameter]s its route names where it reads them",
            Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fragments_url_made_by_hand_is_refused()
    {
        var output = await Web(source: """
            public static class Program
            {
                public static void Main(string[] args) =>
                    System.Console.WriteLine(Levee.Web.FragmentUrl.FromRoute(typeof(Program), "/notes", Levee.Web.FragmentMethod.Get).Path);
            }
            """);

        Assert.StartsWith("FragmentUrl.FromRoute makes a fragment's URL by hand", Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    // --- events ---

    private const string Events = """
        using System;
        using System.Collections.Generic;
        using Levee.Web;

        namespace App.Web
        {
            public static class NoteEvents
            {
                public static readonly HxEvent<NoteSaved> Saved = new("note-saved");

                public static HxEvent Cleared { get; } = new("notes-cleared");
            }

            public sealed record NoteSaved(Guid Id, string Text, int Words, bool Pinned, DateTimeOffset At, IReadOnlyList<Tag> Tags, Tag? Main, int? Rank, string? By,
                [property: System.Text.Json.Serialization.JsonPropertyName("URL")] string Url, [property: System.Text.Json.Serialization.JsonIgnore] string Secret);

            public sealed record Tag(string Name);
        }
        """;

    [Fact]
    public async Task An_event_is_typed_for_an_elements_listener_from_its_declaration()
    {
        var output = await Web(source: Events + Program);

        Assert.Empty(output.Errors);
        var file = output.Generated("LeveeWebEvents.g.cs");
        Assert.Contains("""  'note-saved': CustomEvent<{ readonly id: string; readonly text: string; readonly words: number; readonly pinned: boolean; readonly at: string; """
            + """readonly tags: readonly { readonly name: string }[]; readonly main: { readonly name: string } | null; readonly rank: number | null; readonly by: string | null; readonly URL: string }>;""",
            file, StringComparison.Ordinal);
        Assert.Contains("  'notes-cleared': CustomEvent<{ readonly value: null }>;", file, StringComparison.Ordinal);
        Assert.Contains("  // App.Web.NoteEvents.Saved", file, StringComparison.Ordinal);
        Assert.Contains("interface HTMLElementEventMap extends LeveeWebEvents {}", file, StringComparison.Ordinal);
        // What a web referencing this project reads of its events.
        Assert.Contains("[assembly: global::System.Reflection.AssemblyMetadata(\"Levee.Web.HxEvents\", \"note-saved\\tCustomEvent<", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_types_the_events_its_shared_web_projects_declare_too()
    {
        var shared = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("App.Shared",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""[assembly: System.Reflection.AssemblyMetadata("Levee.Web.HxEvents", "tenant-switched\tCustomEvent<{ readonly tenant: string }>\tApp.Shared.TenantEvents.Switched")]""", cancellationToken: TestContext.Current.CancellationToken)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(shared.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var output = await Probe.CompileAsync(new Probe.Settings("Web", Exe: true, Properties: Project, WarningsAsErrors: true),
            Events + Program, "App.Web", [.. Stack, MetadataReference.CreateFromImage(image.ToArray())]);

        var file = output.Generated("LeveeWebEvents.g.cs");
        Assert.Contains("  // App.Shared.TenantEvents.Switched\n  'tenant-switched': CustomEvent<{ readonly tenant: string }>;", file.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("'note-saved'", file, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public static readonly HxEvent<Detail> E = new(\"e\"); public sealed class Detail { public string Text { get; set; } = \"\"; }",
        "App.Web.Events.E declares an HxEvent, but its detail, Detail, isn't a record")]
    [InlineData("public static readonly HxEvent<string> E = new(\"e\");", "App.Web.Events.E declares an HxEvent, but its detail, string, isn't a record")]
    [InlineData("public static readonly HxEvent<Detail> E = new(\"e\"); public enum Kind { A } public sealed record Detail(Kind Kind);",
        "App.Web.Events.E declares an HxEvent, but Kind isn't what TypeScript reads as it's sent")]
    [InlineData("public static readonly HxEvent<Detail> E = new(\"e\"); public sealed record Detail(IReadOnlyDictionary<string, int> Counts);",
        "App.Web.Events.E declares an HxEvent, but IReadOnlyDictionary<string, int> isn't what TypeScript reads as it's sent")]
    [InlineData("public static readonly HxEvent<Detail> E = new(\"e\"); public sealed record Detail(string Target);",
        "App.Web.Events.E declares an HxEvent, but Detail.Target is sent as 'target', which htmx takes for itself")]
    [InlineData("public static readonly HxEvent<Detail> E = new(\"e\"); public sealed record Detail(Detail? Next);",
        "App.Web.Events.E declares an HxEvent, but Detail holds itself")]
    [InlineData("public static readonly HxEvent E = new(Name); const string Prefix = \"a\"; static string Name => Prefix + \"b\";",
        "App.Web.Events.E declares an HxEvent, but it isn't made from its name as a constant")]
    [InlineData("public static readonly HxEvent E = new(\"note saved\");", "App.Web.Events.E declares an HxEvent, but 'note saved' isn't an event's name")]
    public async Task An_event_the_build_cant_type_is_refused_where_its_declared(string members, string says)
    {
        var output = await Web(source: $$"""
            using System.Collections.Generic;
            using Levee.Web;

            namespace App.Web
            {
                public static class Events
                {
                    {{members}}
                }
            }
            """ + Program);

        Assert.StartsWith(says, Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    // --- LEVEE036: what a component shows is loaded before it renders ---

    private const string Loads = """
        namespace App.Web.Components
        {
            public sealed record Notes(int Count);

            [global::Levee.Web.Fragment("/notes")]
            public partial class NoteList : global::Microsoft.AspNetCore.Components.ComponentBase
            {
                private Notes? _notes;

                protected override async global::System.Threading.Tasks.Task OnInitializedAsync()
                {
                    await global::System.Threading.Tasks.Task.Yield();
                    _notes = new Notes(3);
                }

                protected override void BuildRenderTree(global::Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) =>
                    builder.AddContent(0, _notes!.Count);
            }

            public partial class NoteCount : global::Microsoft.AspNetCore.Components.LayoutComponentBase
            {
                protected override global::System.Threading.Tasks.Task OnParametersSetAsync() => global::System.Threading.Tasks.Task.CompletedTask;
            }
        }
        """;

    [Fact]
    public async Task A_component_that_awaits_before_its_render_is_refused_where_it_overrides()
    {
        var output = await Web(razor: new Dictionary<string, string> { ["/app/App.Web/obj/NoteList.razor.g.cs"] = Loads });

        var errors = output.Errors.Where(d => d.Id == "LEVEE036").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(2, errors.Count);
        Assert.StartsWith("NoteCount overrides OnParametersSetAsync, which static rendering doesn't wait for before it renders", errors[0], StringComparison.Ordinal);
        Assert.StartsWith("NoteList overrides OnInitializedAsync, which static rendering doesn't wait for before it renders", errors[1], StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/obj/NoteList.razor.g.cs", output.Errors.First(d => d.Id == "LEVEE036").Location.GetLineSpan().Path);
    }

    [Fact]
    public async Task A_component_that_loads_first_or_sends_nothing_builds_clean()
    {
        var output = await Web(Files(("Components/NoteList.razor", "@attribute [Fragment(\"/notes\")]\n@inherits Fragment<Notes>\n<p>@Data.Count</p>")), razor: new Dictionary<string, string>
        {
            ["/app/App.Web/obj/NoteList.razor.g.cs"] = """
                namespace App.Web.Components
                {
                    using Levee;
                    using System.Threading;
                    using System.Threading.Tasks;

                    public sealed record Notes(int Count);

                    [global::Levee.Web.Fragment("/notes")]
                    public partial class NoteList : global::Levee.Web.Fragment<Notes>
                    {
                        protected override Task<Result<Notes>> LoadAsync(CancellationToken ct) => Task.FromResult<Result<Notes>>(new Notes(3));

                        protected override void BuildRenderTree(global::Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) =>
                            builder.AddContent(0, Data.Count);
                    }

                    public partial class Greeting : global::Microsoft.AspNetCore.Components.ComponentBase
                    {
                        private string _said = "";

                        protected override void OnInitialized() => _said = "Hello";

                        protected override void BuildRenderTree(global::Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) =>
                            builder.AddContent(0, _said);

                        // Not ComponentBase's: a method of the same name of its own.
                        public Task OnInitializedAsync(int times) => Task.CompletedTask;
                    }
                }
                """,
        });

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task Without_LeveeWeb_a_component_is_held_to_none_of_it()
    {
        var output = await Web(razor: new Dictionary<string, string> { ["/app/App.Web/obj/NoteList.razor.g.cs"] = Loads.Replace("[global::Levee.Web.Fragment(\"/notes\")]", "", StringComparison.Ordinal) }, levee: false);

        Assert.DoesNotContain(output.Errors, d => d.Id == "LEVEE036");
    }
}
