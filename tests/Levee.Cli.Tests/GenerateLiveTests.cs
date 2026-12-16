namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate live</c> writes and refuses, without building; ScaffoldWebTests builds what it writes into
/// a scaffold's webs and runs its tests.
/// </summary>
public sealed class GenerateLiveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-live-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Output, string Error)> Run(string directory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, directory, ct: TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }

    private string App => Path.Combine(_dir, "Acme.Billing");

    private string Site => Path.Combine(App, "src", "Acme.Billing.Site");

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([App, .. path]));

    private async Task Scaffold(params string[] webs)
    {
        Assert.Equal(0, (await Run(_dir, ["new", "Acme.Billing", .. webs.SelectMany(w => new[] { "--web", w }), "--no-build"])).Code);
        Directory.CreateDirectory(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes"));
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes", "NoteView.cs"), """
            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt);
            """, TestContext.Current.CancellationToken);
        Assert.Equal(0, (await Run(App, "generate", "operation", "notes.watch", "WatchNotes", "--subscription", "--result", "NoteView", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A tenant's notes as they change.")).Code);
    }

    private async Task List() => Assert.Equal(0, (await Run(App, "generate", "operation", "notes.list", "ListNotes", "--result", "IReadOnlyList<NoteView>",
        "--scoped-by", "Tenant", "--access", "member", "--summary", "A tenant's notes.")).Code);

    /// <summary>Every file under the app, so a refusal is seen to write nothing.</summary>
    private string[] Tree() => [.. Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{f}:{File.GetLastWriteTimeUtc(f).Ticks}")];

    [Fact]
    public async Task Its_test_gives_the_web_the_identity_providers_settings()
    {
        await Scaffold("Site");
        await List();

        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);

        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NotesPageTests.cs");
        Assert.Contains("web.UseSetting(\"Identity:Authority\", \"https://identity.test/\");\n        web.UseSetting(\"Identity:ClientId\", \"web\");\n        web.UseSetting(\"Identity:ClientSecret\", \"web-secret\");", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_writes_the_list_the_stream_pushing_it_the_page_following_it_and_their_test()
    {
        await Scaffold("Site");
        await List();

        var (code, output, error) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");

        Assert.Equal((0, ""), (code, error));
        var fragment = Read("src", "Acme.Billing.Site", "Components", "NotesList.razor");
        Assert.StartsWith("@using Acme.Billing.Contracts.Notes\n@attribute [Fragment(\"/notes/{tenant}/list\")]\n@inherits Fragment<IReadOnlyList<NoteView>>\n", fragment, StringComparison.Ordinal);
        Assert.Contains("Platform.SendAsync(new ListNotes(Tenant), ct);", fragment, StringComparison.Ordinal);
        Assert.Contains("[Parameter, EditorRequired] public string Tenant { get; set; } = \"\";", fragment, StringComparison.Ordinal);
        Assert.Contains("<dt class=\"text-muted-foreground\">Text</dt><dd>@item.Text</dd>", fragment, StringComparison.Ordinal);
        // Each row by its identity, which the morph matches a pushed row by.
        Assert.Contains("<li id=\"@($\"notes-{item.Id}\")\" class=", fragment, StringComparison.Ordinal);
        Assert.Contains("<dd><acme-time><time datetime=\"@(item.CreatedAt.ToString(\"O\", CultureInfo.InvariantCulture))\">", fragment, StringComparison.Ordinal);
        var stream = Read("src", "Acme.Billing.Site", "NotesLive.cs");
        Assert.Contains("public static SseEvent Changed { get; } = new(\"notes\");", stream, StringComparison.Ordinal);
        Assert.Contains("""
                    app.MapGet("/notes/{tenant}/stream", (string tenant, LeveeClient platform) =>
                        platform.Live(new WatchNotes(tenant), LiveEvent.Push(Changed, NotesList.For(tenant))));
            """, stream, StringComparison.Ordinal);
        var page = Read("src", "Acme.Billing.Site", "Components", "Pages", "Notes.razor");
        Assert.StartsWith("@page \"/notes/{tenant}\"\n", page, StringComparison.Ordinal);
        Assert.Contains("<HxLive Stream=\"@($\"/notes/{Uri.EscapeDataString(Tenant)}/stream\")\">", page, StringComparison.Ordinal);
        Assert.Contains("<HxRegion Get=\"@NotesList.For(Tenant)\" Push=\"@NotesLive.Changed\" Rendered=\"true\" id=\"notes\" />", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<NotesList", page, StringComparison.Ordinal);
        Assert.DoesNotContain("sse-", page, StringComparison.Ordinal);
        var program = Read("src", "Acme.Billing.Site", "Program.cs");
        Assert.Contains("using Acme.Billing.Site;\nusing Acme.Billing.Site.Components;\n", program, StringComparison.Ordinal);
        Assert.Contains("}\n\napp.MapNotesLive();\n\n// The pages, and each fragment", program, StringComparison.Ordinal);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NotesPageTests.cs");
        Assert.Contains("_platform.Stream(\"notes.watch\", Changes);", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Contains(\"<dd>Text 2</dd>\", stream, StringComparison.Ordinal);", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Contains(\"id=\\\"notes-00000000-0000-0000-0000-000000000002\\\"\", stream, StringComparison.Ordinal);", test, StringComparison.Ordinal);
        // The stream opened as the page wrote it: a write between the two is pushed as it opens, and nothing when there's none.
        Assert.Contains("A_write_between_the_pages_render_and_its_streams_opening_is_pushed_as_it_opens()", test, StringComparison.Ordinal);
        Assert.Contains("_platform.Stream(\"notes.watch\", Opening);", test, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"Text 1\",\"createdAt\":\"2026-11-29T09:00:00+00:00\"", test, StringComparison.Ordinal);
        Assert.Contains("public void Stream(string subscription, string events)", Read("tests", "Acme.Billing.BrowserTests", "Webs", "StubPlatform.cs"), StringComparison.Ordinal);
        Assert.Contains("open /notes/acme", output, StringComparison.Ordinal);
        Assert.Contains("dotnet test --filter Acme.Billing.BrowserTests.Site.NotesPageTests", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// A row is keyed by what tells it from every other: its Id, or the member named for the row, never another id the rows
    /// share; and the test expects the id its fixture's sample renders, however the member's type is written.
    /// </summary>
    [Theory]
    [InlineData("Guid TenantId, Guid NoteId, string Text", "NoteId", "00000000-0000-0000-0000-000000000002")]
    [InlineData("Guid TenantId, string Text", null, null)]
    [InlineData("System.Guid? Id, string Text", "Id", "00000000-0000-0000-0000-000000000002")]
    [InlineData("int Id, string Text", "Id", "2")]
    public async Task A_row_is_keyed_by_its_own_identity_and_its_test_by_its_sample(string members, string? identity, string? second)
    {
        await Scaffold("Site");
        await List();
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes", "NoteView.cs"), $"""
            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView({members});
            """, TestContext.Current.CancellationToken);

        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);

        var fragment = Read("src", "Acme.Billing.Site", "Components", "NotesList.razor");
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NotesPageTests.cs");
        if (identity is null)
        {
            Assert.DoesNotContain("<li id=", fragment, StringComparison.Ordinal);
            return;
        }
        Assert.Contains($"<li id=\"@($\"notes-{{item.{identity}}}\")\" class=", fragment, StringComparison.Ordinal);
        Assert.Contains($"Assert.Contains(\"id=\\\"notes-{second}\\\"\", stream, StringComparison.Ordinal);", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_tests_fixtures_have_a_value_for_every_member_and_a_method_named_for_one_they_cant_make()
    {
        await Scaffold("Site");
        await List();
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes", "NoteView.cs"), """
            using System.Text.Json.Serialization;
            using Levee;

            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView(Guid Id, string Text, uint Version, ushort Pages, decimal Cost, DateOnly Due, NoteState State, Guid? Parent,
                IReadOnlyList<string> Tags, Zip Area);

            public enum NoteState { Open, Done }

            [JsonConverter(typeof(ZipJson))]
            [ValueObject(typeof(string), Pattern = "^[0-9]{5}$")]
            public readonly record struct Zip(string Value);
            """, TestContext.Current.CancellationToken);

        var (code, output, _) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");

        Assert.Equal(0, code);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NotesPageTests.cs");
        Assert.Contains(""""
            private static string One => """[{"id":"00000000-0000-0000-0000-000000000001","text":"Text 1","version":1,"pages":1,"cost":1,"due":"2026-11-29","state":"open","parent":"00000000-0000-0000-0000-000000000001","tags":["Tags 1"],"area":""" + NoteViewArea(1) + """}]""";
            """", test, StringComparison.Ordinal);
        Assert.Contains("private static string NoteViewArea(int n) => throw new NotImplementedException(\"NoteView.Area is a Zip this test has no value of", test, StringComparison.Ordinal);
        Assert.Contains("Its test has no value of NoteView.Area: Zip is written as a string matching ^[0-9]{5}$, which the test can't make one of. Fix: write NoteViewArea in tests/Acme.Billing.BrowserTests/Site/NotesPageTests.cs",
            output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_page_maps_its_stream_beside_the_first()
    {
        await Scaffold("Site");
        await List();
        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);

        var (code, _, error) = await Run(App, "generate", "live", "Board", "--from", "WatchNotes");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("app.MapNotesLive();\napp.MapBoardLive();\n\n// The pages", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Equal(1, Read("src", "Acme.Billing.Site", "Program.cs").Split("using Acme.Billing.Site;\n").Length - 1);
    }

    [Fact]
    public async Task A_subscription_that_takes_nothing_is_a_page_at_a_route_of_its_own_name()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        Assert.Equal(0, (await Run(App, "generate", "operation", "health.ticks", "WatchTicks", "--subscription", "--result", "Pong", "--unscoped",
            "--access", "anyone", "--summary", "The platform's time as it passes.")).Code);
        Assert.Equal(0, (await Run(App, "generate", "operation", "health.recent", "RecentTicks", "--result", "IReadOnlyList<Pong>", "--unscoped",
            "--access", "anyone", "--summary", "The platform's last times.")).Code);

        var (code, _, error) = await Run(App, "generate", "live", "Ticks", "--from", "WatchTicks");

        Assert.Equal((0, ""), (code, error));
        var page = Read("src", "Acme.Billing.Site", "Components", "Pages", "Ticks.razor");
        Assert.Contains("<HxLive Stream=\"/ticks/stream\">", page, StringComparison.Ordinal);
        Assert.Contains("<HxRegion Get=\"@TicksList.For()\" Push=\"@TicksLive.Changed\" Rendered=\"true\" id=\"ticks\" />", page, StringComparison.Ordinal);
        Assert.DoesNotContain("@code", page, StringComparison.Ordinal);
        Assert.Contains("app.MapGet(\"/ticks/stream\", (LeveeClient platform) =>", Read("src", "Acme.Billing.Site", "TicksLive.cs"), StringComparison.Ordinal);
        // Pong's one member is an instant, so the test knows the list rendered by its having something to show.
        Assert.Contains("Assert.DoesNotContain(\"Nothing yet.\", page, StringComparison.Ordinal);", Read("tests", "Acme.Billing.BrowserTests", "Site", "TicksPageTests.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_list_taking_what_the_subscription_takes_it_says_the_command_that_writes_one_and_writes_nothing()
    {
        await Scaffold("Site");
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");

        Assert.Equal(1, code);
        Assert.Contains("an IOperation<IReadOnlyList<NoteView>> taking what WatchNotes takes (string Tenant)", error, StringComparison.Ordinal);
        Assert.Contains("Fix: add it, dotnet levee generate operation notes.list ListNotes --result \"IReadOnlyList<NoteView>\" --scoped-by Tenant --access member", error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_list_named_that_takes_something_else_is_refused_with_its_fix()
    {
        await Scaffold("Site");
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes", "SearchNotes.cs"), """
            using Levee;

            namespace Acme.Billing.Contracts.Notes;

            [Operation("notes.search", "member", Summary = "Notes matching a text.", Unscoped = true)]
            public sealed record SearchNotes(string Text) : IOperation<IReadOnlyList<NoteView>>;
            """, TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes", "--list", "SearchNotes");

        Assert.Equal(1, code);
        Assert.Contains("SearchNotes isn't a list the page can load: it's an IOperation<IReadOnlyList<NoteView>> taking what WatchNotes takes (string Tenant)", error, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_it_cant_find_or_whose_member_no_route_carries_is_refused_with_its_fix()
    {
        await Scaffold("Site");
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes", "WatchFiltered.cs"), """
            using Levee;

            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteFilter(string Text);

            [Operation("notes.filtered", "member", Summary = "Notes matching a filter.", Unscoped = true)]
            public sealed record WatchFiltered(NoteFilter Filter) : ISubscription<NoteView>;
            """, TestContext.Current.CancellationToken);

        var missing = await Run(App, "generate", "live", "Notes", "--from", "WatchNothing");
        var unroutable = await Run(App, "generate", "live", "Notes", "--from", "WatchFiltered");

        Assert.Equal(1, missing.Code);
        Assert.Contains("Contracts declares no subscription WatchNothing; nothing was written. Fix: --from one it declares: WatchFiltered, WatchNotes.", missing.Error, StringComparison.Ordinal);
        Assert.Equal(1, unroutable.Code);
        Assert.Contains("WatchFiltered's Filter is a NoteFilter, which a page's route doesn't carry; nothing was written. Fix: ", unroutable.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Site, "Components", "Pages", "Notes.razor")));
    }

    [Theory]
    [InlineData("Home", "Acme.Billing.Site already has a page Home; nothing was written. Fix: ")]
    [InlineData("Hello", "Acme.Billing.Site already has a component HelloList; nothing was written. Fix: ")]
    [InlineData("notes", "'notes' isn't a page's name. Fix: ")]
    public async Task A_name_thats_taken_or_not_a_name_is_refused_writing_nothing(string page, string said)
    {
        await Scaffold("Site");
        await List();
        // A component in another folder named as the page's list would be.
        Directory.CreateDirectory(Path.Combine(Site, "Components", "Shared"));
        await File.WriteAllTextAsync(Path.Combine(Site, "Components", "Shared", "HelloList.razor"), "<p>Hello.</p>\n", TestContext.Current.CancellationToken);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "live", page, "--from", "WatchNotes");

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Run_twice_it_refuses_the_page_it_wrote()
    {
        await Scaffold("Site");
        await List();
        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);

        var (code, _, error) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");

        Assert.Equal(1, code);
        Assert.Contains("Acme.Billing.Site already has a page Notes; nothing was written. Fix: name the page another way (dotnet levee generate live OpenNotes --from WatchNotes)", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_two_webs_it_asks_which_and_refuses_one_that_isnt()
    {
        await Scaffold("Site", "Admin");
        await List();

        var unsaid = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");
        var unknown = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes", "--web", "Portal");
        var chosen = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes", "--web", "Admin");

        Assert.Contains("Acme.Billing has 2 webs (Admin, Site), so which the page joins isn't clear; nothing was written. Fix: --web Admin.", unsaid.Error, StringComparison.Ordinal);
        Assert.Contains("Acme.Billing has no web Portal; nothing was written. Fix: --web one of Admin, Site.", unknown.Error, StringComparison.Ordinal);
        Assert.Equal(0, chosen.Code);
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Admin", "Components", "Pages", "Notes.razor")));
        Assert.True(File.Exists(Path.Combine(App, "tests", "Acme.Billing.BrowserTests", "Admin", "NotesPageTests.cs")));
    }

    [Fact]
    public async Task An_app_with_no_web_is_told_to_write_one()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);

        var (code, _, error) = await Run(App, "generate", "live", "Notes", "--from", "WatchNotes");

        Assert.Equal(1, code);
        Assert.Contains("Acme.Billing has no web to write the page into; nothing was written. Fix: write one first, dotnet levee generate web Site.", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_written_beside_a_web_and_a_web_written_beside_a_subscription_name_generate_live_next()
    {
        await Scaffold("Site");
        var (_, subscribed, _) = await Run(App, "generate", "operation", "notes.board", "WatchBoard", "--subscription", "--result", "NoteView", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A board's notes.");
        var (_, web, _) = await Run(App, "generate", "web", "Admin");

        Assert.Contains("dotnet levee generate live Board --from WatchBoard   # a page following WatchBoard", subscribed, StringComparison.Ordinal);
        Assert.Contains("dotnet levee generate live Board --from WatchBoard --web Admin   # a page following WatchBoard", web, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_help_says_what_it_writes()
    {
        var (code, output, _) = await Run(_dir, "generate", "live", "--help");

        Assert.Equal(0, code);
        Assert.StartsWith("Usage:\n  dotnet levee generate live <Page> --from SUBSCRIPTION [--web NAME] [--list OPERATION]\n", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("LiveEvent.Push", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("Notes", "notes")]
    [InlineData("OpenOrders", "open-orders")]
    public void A_pages_route_and_event_are_its_name_in_kebab_case(string page, string kebab) => Assert.Equal(kebab, GenerateLive.Kebab(page));
}
