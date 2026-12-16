namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate form</c> writes and refuses, without building; ScaffoldWebTests builds what it writes into
/// a scaffold's web and runs its test.
/// </summary>
public sealed class GenerateFormTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-form-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Code, string Output, string Error)> Run(string directory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, directory, ct: Ct);
        return (code, output.ToString(), error.ToString());
    }

    private string App => Path.Combine(_dir, "Acme.Billing");

    private string Notes => Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes");

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([App, .. path]));

    private string[] Tree() => [.. Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{f}:{File.GetLastWriteTimeUtc(f).Ticks}")];

    /// <summary>A web, and a write creating a note: its own id, its scope, and a field of each kind a reader types.</summary>
    private async Task Web(string create = """
        public sealed record CreateNote(Guid Id, string Tenant, string Text, int Priority, NoteState State, DateOnly? Due, bool Pinned, string? Title = null)
            : IOperation<NoteView>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        """)
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        Directory.CreateDirectory(Notes);
        await File.WriteAllTextAsync(Path.Combine(Notes, "NoteView.cs"), """
            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView(Guid Id, string Text, uint Version);

            public enum NoteState { Open, Done }
            """, Ct);
        await Operation($"""
            [Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
            {create}
            """);
    }

    private Task Operation(string declared, string file = "CreateNote.cs") => File.WriteAllTextAsync(Path.Combine(Notes, file), $"""
        using Levee;

        namespace Acme.Billing.Contracts.Notes;

        {declared}
        """, Ct);

    [Fact]
    public async Task It_writes_the_post_fragment_its_form_its_event_a_new_page_and_their_test()
    {
        await Web();

        var (code, output, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes");

        Assert.Equal((0, ""), (code, error));
        var fragment = Read("src", "Acme.Billing.Site", "Components", "NewNote.razor");
        Assert.StartsWith("@using Acme.Billing.Contracts.Notes\n@attribute [Fragment(\"/notes/{tenant}/new-note\", Method = FragmentMethod.Post)]\n@inherits Fragment<NoteView>\n",
            fragment, StringComparison.Ordinal);
        Assert.Contains("<NewNoteForm Tenant=\"@Tenant\" Id=\"@Id\" Text=\"@Text\" Priority=\"@Priority\" State=\"@State\" Due=\"@Due\" Pinned=\"@Pinned\" Title=\"@Title\" Refused=\"@Refused\" />",
            fragment, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public string Tenant { get; set; } = \"\";", fragment, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public string? Priority { get; set; }", fragment, StringComparison.Ordinal);
        Assert.Contains("""
                    if (!(int.TryParse(Priority, NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)))
                    {
                        invalid["priority"] = ["Write a whole number."];
                    }
            """, fragment, StringComparison.Ordinal);
        Assert.Contains("if (!(Enum.TryParse<NoteState>(State, out var state) && Enum.IsDefined(state)))", fragment, StringComparison.Ordinal);
        Assert.Contains("""
                    DateOnly? due = null;
                    if (!string.IsNullOrWhiteSpace(Due))
                    {
                        if (DateOnly.TryParse(Due, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dueRead))
            """, fragment, StringComparison.Ordinal);
        Assert.Contains("var sent = await Platform.SendAsync(new CreateNote(id, Tenant, Text ?? \"\", priority, state, due, Pinned == \"true\", (string.IsNullOrEmpty(Title) ? null : Title)), ct);",
            fragment, StringComparison.Ordinal);
        Assert.Contains(".Trigger(NewNoteEvents.Sent, new NewNoteSent(id, Tenant, Text ?? \"\", priority, state.ToString(), due, Pinned == \"true\", (string.IsNullOrEmpty(Title) ? null : Title)));",
            fragment, StringComparison.Ordinal);

        var form = Read("src", "Acme.Billing.Site", "Components", "NewNoteForm.razor");
        Assert.Contains("<HxForm Post=\"@NewNote.For(Tenant)\" id=\"new-note\"", form, StringComparison.Ordinal);
        // Every control by an id of the form's, so a morph keeps the reader's focus on the one it was on.
        Assert.Contains("<button id=\"new-note-submit\" type=\"submit\"", form, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"id\" value=\"@Id\" />", form, StringComparison.Ordinal);
        Assert.Contains("<input id=\"new-note-priority\" name=\"priority\" type=\"number\" step=\"1\" inputmode=\"numeric\" value=\"@Priority\" aria-invalid=\"@(Invalid(\"priority\"))\" aria-describedby=\"new-note-priority-error\"",
            form, StringComparison.Ordinal);
        Assert.Contains("<input id=\"new-note-due\" name=\"due\" type=\"date\" value=\"@Due\"", form, StringComparison.Ordinal);
        Assert.Contains("<input id=\"new-note-pinned\" name=\"pinned\" type=\"checkbox\" value=\"true\" checked=\"@(Pinned == \"true\")\"", form, StringComparison.Ordinal);
        Assert.Contains("@foreach (var option in Enum.GetNames<NoteState>())", form, StringComparison.Ordinal);
        Assert.Contains("""
                @if (Error("text") is { } textError)
                {
                    <p id="new-note-text-error" class="text-sm text-destructive">@textError</p>
                }
            """, form, StringComparison.Ordinal);
        Assert.Contains("private static readonly string[] Shown = [\"text\", \"priority\", \"state\", \"due\", \"pinned\", \"title\"];", form, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public string? Id { get; set; } = Guid.NewGuid().ToString();", form, StringComparison.Ordinal);
        Assert.Contains(">Create note</button>", form, StringComparison.Ordinal);

        var events = Read("src", "Acme.Billing.Site", "NewNoteEvents.cs");
        Assert.Contains("public static readonly HxEvent<NewNoteSent> Sent = new(\"new-note-sent\");", events, StringComparison.Ordinal);
        Assert.Contains("internal sealed record NewNoteSent(Guid Id, string Tenant, string Text, int Priority, string State, DateOnly? Due, bool Pinned, string? Title);", events, StringComparison.Ordinal);

        var page = Read("src", "Acme.Billing.Site", "Components", "Pages", "Notes.razor");
        Assert.StartsWith("@page \"/notes/{tenant}\"\n", page, StringComparison.Ordinal);
        Assert.Contains("    <NewNoteForm Tenant=\"@Tenant\" />\n", page, StringComparison.Ordinal);

        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NewNoteFormTests.cs");
        Assert.Contains("new HttpRequestMessage(HttpMethod.Post, \"/notes/acme/new-note\")", test, StringComparison.Ordinal);
        Assert.Contains("[new(\"id\", \"00000000-0000-0000-0000-000000000001\"), new(\"text\", \"\"\"Text 1\"\"\"), new(\"priority\", \"1\"), new(\"state\", \"Open\")",
            test, StringComparison.Ordinal);
        Assert.Contains("Assert.Contains(\"\\\"tenant\\\":\\\"acme\\\"\", input, StringComparison.Ordinal);", test, StringComparison.Ordinal);
        Assert.Contains("Assert.Contains(\"\\\"state\\\":\\\"open\\\"\", input, StringComparison.Ordinal);", test, StringComparison.Ordinal);
        Assert.Contains("[InlineData(\"text\", \"new-note-text\")]", test, StringComparison.Ordinal);
        Assert.Contains("[InlineData(\"$.text\", \"new-note-text\")]", test, StringComparison.Ordinal);
        Assert.Contains("var page = await client.GetStringAsync(\"/notes/acme\", Ct);\n        Assert.Contains(\"hx-post=\\\"/notes/acme/new-note\\\"\", page", test, StringComparison.Ordinal);
        Assert.Contains("\"\\\"new-note-sent\\\":\"", test, StringComparison.Ordinal);
        Assert.Contains("dotnet test --filter Acme.Billing.BrowserTests.Site.NewNoteFormTests", output, StringComparison.Ordinal);
        Assert.Contains("this.on(document, 'new-note-sent'", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_test_gives_the_web_the_identity_providers_settings_which_a_web_moved_to_the_hosts_sign_in_reads()
    {
        await Web();

        Assert.Equal(0, (await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes")).Code);

        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NewNoteFormTests.cs");
        Assert.Contains("web.UseSetting(\"Identity:Authority\", \"https://identity.test/\");\n        web.UseSetting(\"Identity:ClientId\", \"web\");\n        web.UseSetting(\"Identity:ClientSecret\", \"web-secret\");", test, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Operation(")]
    [InlineData("[Levee.OperationAttribute (")]
    [InlineData("[System.Obsolete, global::Levee.Operation(")]
    [InlineData("[Operation(/* as the catalog spells it */ @")]
    public async Task The_operation_is_named_by_its_type_or_as_the_catalog_spells_it(string opening)
    {
        await Web();
        await Operation($$"""
            {{opening}}"notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
            public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);

        var (code, output, error) = await Run(App, "generate", "form", "NewNote", "--operation", "notes.create", "--on", "Notes");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("NewNoteForm sends CreateNote", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Names.Create")]
    [InlineData("\"notes.\" + \"create\"")]
    public async Task An_operation_named_otherwise_than_by_a_literal_is_refused_rather_than_stubbed_under_another_name(string named)
    {
        await Web();
        await Operation($$"""
            public static class Names { public const string Create = "notes.create"; }

            [Operation({{named}}, "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
            public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes");

        Assert.Equal(1, code);
        Assert.Contains("CreateNote's [Operation] names it otherwise than by a literal, so what the platform serves it as can't be read here; nothing was written. "
            + "Fix: name it with a literal on CreateNote, [Operation(\"<your-area>.<your-verb>\", \"<your-access>\")].", error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Theory]
    [InlineData("notes.missing", "Contracts declares no operation notes.missing; nothing was written. Fix: --operation one it declares, or write it first: "
        + "dotnet levee generate operation notes.missing <YourType> --writes")]
    [InlineData("MissingNote", "Contracts declares no operation MissingNote; nothing was written. Fix: --operation one it declares, or write it first: "
        + "dotnet levee generate operation <your-area>.<your-verb> MissingNote --writes")]
    [InlineData("archive", "Contracts declares no operation archive; nothing was written. Fix: --operation one it declares, or write it first: "
        + "dotnet levee generate operation archive <YourType> --writes")]
    [InlineData("member", "Contracts declares no operation member;")]
    public async Task An_operation_contracts_doesnt_declare_is_told_the_command_that_writes_it(string named, string said)
    {
        await Web();
        // Named by a constant, its access word its only literal: never taken for its name.
        await Operation("""
            public static class Names { public const string Create = "notes.create"; }

            [Operation(Names.Create, "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
            public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", named, "--on", "Notes");

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task On_a_page_the_web_has_it_goes_after_its_heading_its_route_the_pages()
    {
        await Web();
        Assert.Equal(0, (await Run(App, "generate", "operation", "notes.watch", "WatchNotes", "--subscription", "--result", "NoteView", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A tenant's notes as they change.")).Code);
        Assert.Equal(0, (await Run(App, "generate", "operation", "notes.list", "ListNotes", "--result", "IReadOnlyList<NoteView>", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A tenant's notes.")).Code);
        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes", "--set", "State=Done");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("<h1 class=\"text-2xl font-semibold\">Notes</h1>\n    <NewNoteForm Tenant=\"@Tenant\" />\n    @* One stream per page.",
            Read("src", "Acme.Billing.Site", "Components", "Pages", "Notes.razor"), StringComparison.Ordinal);
        var fragment = Read("src", "Acme.Billing.Site", "Components", "NewNote.razor");
        Assert.Contains("@attribute [Fragment(\"/notes/{tenant}/new-note\", Method = FragmentMethod.Post)]", fragment, StringComparison.Ordinal);
        Assert.Contains("new CreateNote(id, Tenant, Text ?? \"\", priority, NoteState.Done, due,", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"state\"", Read("src", "Acme.Billing.Site", "Components", "NewNoteForm.razor"), StringComparison.Ordinal);
        // The page reads the platform as it renders, so the test takes its token from one that doesn't.
        Assert.Contains("GetStringAsync(\"/\", Ct)", Read("tests", "Acme.Billing.BrowserTests", "Site", "NewNoteFormTests.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_member_left_to_its_default_is_sent_by_name()
    {
        await Web("""
            public sealed record CreateNote(Guid Id, string Tenant, string Text, IReadOnlyList<string>? Tags = null) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote");

        Assert.Equal((0, ""), (code, error));
        var fragment = Read("src", "Acme.Billing.Site", "Components", "NewNote.razor");
        Assert.Contains("@attribute [Fragment(\"/new-note/{tenant}\", Method = FragmentMethod.Post)]\n@inherits Fragment<Unit>\n", fragment, StringComparison.Ordinal);
        Assert.Contains("new CreateNote(Id: id, Tenant: Tenant, Text: Text ?? \"\")", fragment, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "Components", "Pages", "Notes.razor")));
    }

    [Theory]
    [InlineData("""
        public sealed record CreateNote(Guid Id, string Tenant, IReadOnlyList<string> Tags) : IOperation<Unit>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        """, "CreateNote's IReadOnlyList<string> Tags is no field a reader types (text, a number, a bool, an enum, a date or time, a value object that parses text, or the form's own Guid Id) "
        + "and the page's route doesn't carry it; nothing was written. Fix: give it a default in CreateNote, or write the form by hand (docs/web.md#failures-and-422).")]
    [InlineData("""
        public sealed record CreateNote(Guid Id, string Tenant, Guid Board) : IOperation<Unit>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        """, "Fix: --set Board=<YourValue> for one the form always sends, give it a default in CreateNote, or write the form by hand")]
    [InlineData("""
        public sealed record CreateNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            uint IVersionedOperation.ExpectedVersion => Version;
            Guid IVersionedOperation<Guid>.RootId => Id;
        }
        """, "CreateNote is held to the version its caller saw, which a form written blank has none of; nothing was written. Fix: a button on a live list's rows sends the row's "
        + "(dotnet levee generate action <YourAction> --on <YourPage> --operation CreateNote)")]
    public async Task An_operation_a_form_cant_send_is_refused_with_its_fix_writing_nothing(string create, string said)
    {
        await Web(create);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes");

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_page_whose_route_doesnt_carry_the_scope_is_refused_rather_than_a_field_for_it()
    {
        await Web();
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Home");

        Assert.Equal(1, code);
        Assert.Contains("CreateNote's Tenant is its scope, which the page's route carries, never a field its reader types; nothing was written. Fix: --on a page whose route has {tenant}, "
            + "or a new page's name (dotnet levee generate form NewNote --operation CreateNote --on <YourPage>)", error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_value_object_that_parses_text_is_a_field_and_one_held_to_a_pattern_is_a_hole_in_its_test()
    {
        await Web("""
            public sealed record CreateNote(Guid Id, string Tenant, EmailAddress Owner, Serial Code) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }

            [ValueObject(typeof(string), Format = "email")]
            public readonly partial record struct EmailAddress
            {
                public static bool TryParse(string? text, out EmailAddress address) => throw new NotImplementedException();
            }

            [ValueObject(typeof(string), Pattern = "^[A-Z]{3}$")]
            public readonly partial record struct Serial
            {
                public static bool TryParse(string? text, out Serial serial) => throw new NotImplementedException();
            }
            """);

        var (code, output, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("if (!(EmailAddress.TryParse(Owner, out var owner)))", Read("src", "Acme.Billing.Site", "Components", "NewNote.razor"), StringComparison.Ordinal);
        var form = Read("src", "Acme.Billing.Site", "Components", "NewNoteForm.razor");
        Assert.Contains("<input id=\"new-note-owner\" name=\"owner\" type=\"text\" inputmode=\"email\" autocomplete=\"email\" autocapitalize=\"off\" spellcheck=\"false\"", form,
            StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"email\"", form, StringComparison.Ordinal);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "NewNoteFormTests.cs");
        Assert.Contains("new(\"code\", NewNoteCode())", test, StringComparison.Ordinal);
        Assert.Contains("private static string NewNoteCode() => throw new NotImplementedException(", test, StringComparison.Ordinal);
        Assert.Contains("Its test has no value of CreateNote.Code: Serial is held to a pattern, which the test can't make text of. Fix: write NewNoteCode in tests/Acme.Billing.BrowserTests/Site/NewNoteFormTests.cs",
            output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_twice_it_refuses_the_form_it_wrote()
    {
        await Web();
        Assert.Equal(0, (await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes")).Code);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes");

        Assert.Equal(1, code);
        Assert.Contains("NewNote is taken in Acme.Billing.Site or its Contracts; nothing was written. Fix: name the form another way (dotnet levee generate form <YourForm> --operation CreateNote)",
            error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Its_help_says_what_it_writes()
    {
        var (code, output, _) = await Run(_dir, "generate", "form", "--help");

        Assert.Equal(0, code);
        Assert.StartsWith("Usage:\n  dotnet levee generate form <Name> --operation OPERATION [--on PAGE] [--set MEMBER=VALUE]... [--web NAME]\n",
            output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("HxEvent", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }
}
