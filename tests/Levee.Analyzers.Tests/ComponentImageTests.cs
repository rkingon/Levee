using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An image beside a component is the component's: the build writes a member for it on every component in its folder
/// (<c>TicketCard.Images.EmptyState</c>), so one renamed or removed fails the build where it's used, and LEVEE042 refuses
/// the image named by hand, an <c>&lt;img src&gt;</c> or a <c>ComponentImage</c> made in code, and one no member can name.
/// </summary>
public sealed class ComponentImageTests
{
    private const string Listing = "obj/Debug/net10.0/levee-images.txt";

    private static Task<Probe.Output> Web(string listing, string source = FragmentRulesTests.Program, IReadOnlyDictionary<string, string>? razor = null,
        params (string Path, string Text)[] files) =>
        FragmentRulesTests.Web(FragmentRulesTests.Files([(Listing, listing), .. files]), source, razor);

    private static List<string> Messages(Probe.Output output) =>
        [.. output.Errors.Where(d => d.Id == "LEVEE042").Select(d => d.GetMessage(CultureInfo.InvariantCulture))];

    private const string Tickets = "Features/Tickets/empty-state.png|1200|800\nFeatures/Tickets/logo.svg|48|24\n";

    [Fact]
    public async Task Every_component_in_the_folder_gets_a_member_for_each_image_beside_it_carrying_its_key_and_size()
    {
        var output = await Web(Tickets, """
            public static class Program
            {
                public static void Main(string[] args)
                {
                    var card = App.Web.Features.Tickets.TicketCard.Images.EmptyState;
                    var list = App.Web.Features.Tickets.TicketList.Images.Logo;
                    System.Console.WriteLine($"{card.Key} {card.Width} {card.Height} {list.Key}");
                }
            }
            """, files: [("Features/Tickets/TicketCard.razor", "<p>A ticket</p>"), ("Features/Tickets/TicketList.razor", "<ul></ul>"), ("Features/Home.razor", "<p>Home</p>")]);

        Assert.Empty(output.Errors);
        var card = output.Generated("App.Web.Features.Tickets.TicketCard.Images.g.cs");
        Assert.Contains("partial class TicketCard", card, StringComparison.Ordinal);
        Assert.Contains("public static global::Levee.Web.ComponentImage EmptyState { get; } = global::Levee.Web.ComponentImage.FromBuild(\"App.Web/Features/Tickets/empty-state.png\", 1200, 800);", card, StringComparison.Ordinal);
        Assert.Contains("public static global::Levee.Web.ComponentImage Logo { get; }", output.Generated("App.Web.Features.Tickets.TicketList.Images.g.cs"), StringComparison.Ordinal);
        // A component in another folder has none of them.
        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Home.Images.g.cs", StringComparison.Ordinal));
        Assert.Contains("[assembly: global::System.Reflection.AssemblyMetadata(\"Levee.Web.Image\", \"App.Web/Features/Tickets/logo.svg\")]",
            output.Generated("LeveeComponentImages.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_image_removed_fails_the_build_where_its_member_is_used()
    {
        var output = await Web("Features/Tickets/logo.svg|48|24\n", """
            public static class Program
            {
                public static void Main(string[] args) => System.Console.WriteLine(App.Web.Features.Tickets.TicketCard.Images.EmptyState.Key);
            }
            """, files: ("Features/Tickets/TicketCard.razor", "<p>A ticket</p>"));

        Assert.Contains("CS0117", output.Ids);
    }

    [Fact]
    public async Task A_generic_component_and_one_named_by_its_imports_get_theirs_too()
    {
        var output = await Web("Features/Grid/stripe.png|8|8\n", """
            public static class Program
            {
                public static void Main(string[] args) => System.Console.WriteLine(Acme.Ui.Features.Grid.Table<int>.Images.Stripe.Width);
            }
            """, files: [("_Imports.razor", "@namespace Acme.Ui"), ("Features/Grid/Table.razor", "@typeparam TItem\n<table></table>")]);

        Assert.Empty(output.Errors);
        Assert.Contains("partial class Table<TItem>", output.Generated("Acme.Ui.Features.Grid.Table.Images.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Features/Tickets/logo.png|10|10\nFeatures/Tickets/logo.svg|10|10\n", "TicketCard", "logo.png is beside TicketCard, but logo.svg, beside it, makes the same member (Logo)")]
    [InlineData("Features/Tickets/images.png|10|10\n", "TicketCard", "images.png is beside TicketCard, but its member would be Images, the name of the class that holds it")]
    [InlineData("Features/Tickets/---.png|10|10\n", "TicketCard", "---.png is beside TicketCard, but its name has no letter or digit to make a member of")]
    [InlineData("Features/Tickets/hero.png|10|10\n", "Images", "hero.png is beside Images, but the component it's beside is named Images")]
    public async Task An_image_no_member_can_name_is_refused_on_the_component_beside_it(string listing, string component, string says)
    {
        var output = await Web(listing, files: ($"Features/Tickets/{component}.razor", "<p>A ticket</p>"));

        var message = Assert.Single(Messages(output), m => m.Contains(says, StringComparison.Ordinal));
        Assert.Contains(component == "Images" ? "Fix: rename the component" : "Fix: rename the file so its name makes a member of its own", message, StringComparison.Ordinal);
        Assert.DoesNotContain(output.Errors, d => d.Id != "LEVEE042");
    }

    [Theory]
    [InlineData("<img src=\"empty-state.png\" alt=\"No tickets yet\" class=\"w-40\" />", "empty-state.png", "Alt=\"No tickets yet\"")]
    [InlineData("<img class=\"w-40\" src='./empty-state.png?v=2'>", "./empty-state.png?v=2", "Alt=\"<YourAltText>\"")]
    [InlineData("<img src=\"empty-state.png\" alt=\"\">", "empty-state.png", "Alt=\"\"")]
    [InlineData("<img src=\"empty-state.png\" alt='Say \"hello\"'>", "empty-state.png", "Alt='Say \"hello\"'")]
    public async Task An_img_naming_an_image_beside_its_component_is_told_to_show_its_member(string markup, string written, string alt)
    {
        var output = await Web(Tickets, files: ("Features/Tickets/TicketCard.razor", "<div>\n    " + markup + "\n</div>"));

        var error = Assert.Single(output.Errors);
        Assert.Equal("LEVEE042", error.Id);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith($"TicketCard.razor's <img src=\"{written}\"> names empty-state.png, an image beside TicketCard, by hand", message, StringComparison.Ordinal);
        Assert.Contains($"Fix: <Picture Image=\"@TicketCard.Images.EmptyState\" {alt} />", message, StringComparison.Ordinal);
        Assert.Equal("/app/App.Web/Features/Tickets/TicketCard.razor", error.Location.GetLineSpan().Path);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public async Task A_generic_components_img_is_told_its_member_with_its_type_arguments()
    {
        var output = await Web("Features/Grid/stripe.png|8|8\n", files: ("Features/Grid/Table.razor", "@typeparam TItem\n<img src=\"stripe.png\" alt=\"\" />"));

        Assert.Contains("Fix: <Picture Image=\"@(Table<TItem>.Images.Stripe)\" Alt=\"\" />", Assert.Single(Messages(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_root_namespace_no_identifier_takes_is_razors_sanitized()
    {
        var output = await FragmentRulesTests.Web(FragmentRulesTests.Files((Listing, Tickets), ("Features/Tickets/TicketCard.razor", "<p>A ticket</p>")),
            "public static class Program { public static void Main(string[] args) => System.Console.WriteLine(Acme_Ui.Features.Tickets.TicketCard.Images.Logo.Key); }",
            properties: new Dictionary<string, string> { ["ProjectDir"] = "/app/App.Web/", ["RootNamespace"] = "Acme-Ui" });

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("<Picture Image=\"@TicketCard.Images.EmptyState\" Alt=\"No tickets yet\" />")]
    [InlineData("<picture><source srcset=\"wide.png\" media=\"(min-width: 60rem)\" /><img src=\"empty-state.png\" alt=\"\" /></picture>")]
    [InlineData("<img src=\"/empty-state.png\" alt=\"\" />")]
    [InlineData("<img src=\"https://cdn.example.com/empty-state.png\" alt=\"\" />")]
    [InlineData("<img src=\"../Other/empty-state.png\" alt=\"\" />")]
    [InlineData("<img src=\"@Url\" alt=\"\" />")]
    [InlineData("<img src=\"missing.png\" alt=\"\" />")]
    [InlineData("@* <img src=\"empty-state.png\" /> *@")]
    public async Task An_img_that_names_no_image_beside_its_component_isnt_held(string markup)
    {
        var output = await Web(Tickets, files: ("Features/Tickets/TicketCard.razor", markup));

        Assert.Empty(Messages(output));
    }

    [Fact]
    public async Task An_img_in_a_folder_with_no_images_isnt_held()
    {
        var output = await Web(Tickets, files: ("Features/Home.razor", "<img src=\"empty-state.png\" alt=\"\" />"));

        Assert.Empty(Messages(output));
    }

    [Fact]
    public async Task A_component_image_made_by_hand_is_refused_where_the_generated_ones_are_not()
    {
        var output = await Web(Tickets, """
            public static class Program
            {
                public static void Main(string[] args) => System.Console.WriteLine(App.Web.Features.Tickets.TicketCard.Images.EmptyState.Key);
            }

            public static class Shortcuts
            {
                public static readonly Levee.Web.ComponentImage Hero = Levee.Web.ComponentImage.FromBuild("App.Web/hero.png", 10, 10);
            }
            """, files: ("Features/Tickets/TicketCard.razor", "<p>A ticket</p>"));

        var message = Assert.Single(Messages(output));
        Assert.StartsWith("Shortcuts.Hero makes a component image by hand (ComponentImage.FromBuild)", message, StringComparison.Ordinal);
        Assert.Contains("Fix: name the image by its component's member, <YourComponent>.Images.<YourImage>", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_without_Levee_Web_gets_no_members()
    {
        var output = await FragmentRulesTests.Web(FragmentRulesTests.Files((Listing, Tickets), ("Features/Tickets/TicketCard.razor", "<p>A ticket</p>")), levee: false);

        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith(".Images.g.cs", StringComparison.Ordinal));
    }
}
