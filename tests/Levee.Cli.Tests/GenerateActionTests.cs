namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate action</c> writes and refuses, without building; ScaffoldWebTests builds what it writes into
/// a scaffold's web and runs its test.
/// </summary>
public sealed class GenerateActionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-action-").FullName;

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

    /// <summary>A web with a live page of notes, each with its version, and an archive held to the version its caller saw.</summary>
    private async Task Live(string view = "public sealed record NoteView(Guid Id, string Text, uint Version, NoteState State);")
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        Directory.CreateDirectory(Notes);
        await File.WriteAllTextAsync(Path.Combine(Notes, "NoteView.cs"), $$"""
            namespace Acme.Billing.Contracts.Notes;

            {{view}}

            public enum NoteState { Open, Done }
            """, Ct);
        Assert.Equal(0, (await Run(App, "generate", "operation", "notes.watch", "WatchNotes", "--subscription", "--result", "NoteView", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A tenant's notes as they change.")).Code);
        Assert.Equal(0, (await Run(App, "generate", "operation", "notes.list", "ListNotes", "--result", "IReadOnlyList<NoteView>", "--scoped-by", "Tenant",
            "--access", "member", "--summary", "A tenant's notes.")).Code);
        Assert.Equal(0, (await Run(App, "generate", "live", "Notes", "--from", "WatchNotes")).Code);
        await Operation("""
            [Operation("notes.archive", "member", Summary = "Archives a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record ArchiveNote(string Tenant, Guid Id, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                uint IVersionedOperation.ExpectedVersion => Version;
                Guid IVersionedOperation<Guid>.RootId => Id;
            }
            """);
    }

    private Task Operation(string declared, string file = "ArchiveNote.cs") => File.WriteAllTextAsync(Path.Combine(Notes, file), $"""
        using Levee;

        namespace Acme.Billing.Contracts.Notes;

        {declared}
        """, Ct);

    [Fact]
    public async Task Its_test_gives_the_web_the_identity_providers_settings_and_the_operation_is_named_as_the_catalog_spells_it()
    {
        await Live();

        Assert.Equal(0, (await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "notes.archive")).Code);

        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "ArchiveActionTests.cs");
        Assert.Contains("web.UseSetting(\"Identity:Authority\", \"https://identity.test/\");\n        web.UseSetting(\"Identity:ClientId\", \"web\");\n        web.UseSetting(\"Identity:ClientSecret\", \"web-secret\");", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_writes_the_post_fragment_the_button_in_each_row_and_their_test()
    {
        await Live();

        var (code, output, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote", "--confirm", "Archive this note?");

        Assert.Equal((0, ""), (code, error));
        var action = Read("src", "Acme.Billing.Site", "Components", "Archive.razor");
        Assert.StartsWith("@using Acme.Billing.Contracts.Notes\n@attribute [Fragment(\"/notes/{tenant}/{id:guid}/{version}/archive\", Method = FragmentMethod.Post)]\n@inherits Fragment<Unit>\n",
            action, StringComparison.Ordinal);
        Assert.Contains("<NotesList Tenant=\"@Tenant\" />", action, StringComparison.Ordinal);
        Assert.Contains("[Parameter] public string Tenant { get; set; } = \"\";\n\n    [Parameter] public Guid Id { get; set; }\n\n    [Parameter] public uint Version { get; set; }", action, StringComparison.Ordinal);
        Assert.Contains("var sent = await Platform.SendAsync(new ArchiveNote(Tenant, Id, Version), ct);", action, StringComparison.Ordinal);
        Assert.Contains("return sent.Error is { Code: LeveeErrors.Stale } ? Refuse(\"version\", \"This note changed since you saw it, so nothing was done: here it is as it is now.\") : sent;",
            action, StringComparison.Ordinal);
        Assert.Contains("@if (Refused is not null)", action, StringComparison.Ordinal);
        var list = Read("src", "Acme.Billing.Site", "Components", "NotesList.razor");
        Assert.Contains("""
                            </dl>
                            <HxButton Post="@Archive.For(Tenant, item.Id, item.Version)" id="@($"notes-{item.Id}-archive")" Confirm="Archive this note?" class="self-start text-sm text-muted-foreground">Archive</HxButton>
                        </li>
            """, list, StringComparison.Ordinal);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "ArchiveActionTests.cs");
        Assert.Contains(""""
            private const string Before = """[{"id":"00000000-0000-0000-0000-000000000001","text":"Text 1","version":1,"state":"open"}]""";
            """", test, StringComparison.Ordinal);
        Assert.Contains("\"version\":2", test, StringComparison.Ordinal);
        Assert.Contains("Post(\"/notes/acme/00000000-0000-0000-0000-000000000001/1/archive\", token)", test, StringComparison.Ordinal);
        Assert.Contains("hx-post=\\\"/notes/acme/00000000-0000-0000-0000-000000000001/2/archive\\\"", test, StringComparison.Ordinal);
        Assert.Contains("_platform.Refuse(\"notes.archive\", Error.Conflict(LeveeErrors.Stale,", test, StringComparison.Ordinal);
        // The button keeps its row's id and its own across the push, so the morph keeps the reader's focus on it.
        Assert.Contains("Assert.Contains(\"id=\\\"notes-00000000-0000-0000-0000-000000000001-archive\\\"\", stream, StringComparison.Ordinal);", test, StringComparison.Ordinal);
        Assert.Contains("public void Refuse(string operation, Error error)", Read("tests", "Acme.Billing.BrowserTests", "Webs", "StubPlatform.cs"), StringComparison.Ordinal);
        Assert.Contains("dotnet test --filter Acme.Billing.BrowserTests.Site.ArchiveActionTests", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_every_button_sends_is_set_and_a_member_left_out_is_its_default_with_no_stale_answer_for_an_operation_held_to_no_version()
    {
        await Live();
        await Operation("""
            [Operation("notes.mark", "member", Summary = "Sets a note's state.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record MarkNote(string Tenant, Guid Id, NoteState State, bool Notify = true) : IOperation<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """, "MarkNote.cs");

        var (code, _, error) = await Run(App, "generate", "action", "MarkDone", "--on", "Notes", "--operation", "MarkNote", "--set", "State=Done");

        Assert.Equal((0, ""), (code, error));
        var action = Read("src", "Acme.Billing.Site", "Components", "MarkDone.razor");
        Assert.Contains("@attribute [Fragment(\"/notes/{tenant}/{id:guid}/mark-done\", Method = FragmentMethod.Post)]\n@inherits Fragment<NoteView>\n", action, StringComparison.Ordinal);
        Assert.Contains("Platform.SendAsync(new MarkNote(Tenant: Tenant, Id: Id, State: NoteState.Done), ct);", action, StringComparison.Ordinal);
        Assert.DoesNotContain("Stale", action, StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@MarkDone.For(Tenant, item.Id)\" id=\"@($\"notes-{item.Id}-mark-done\")\" class=\"self-start text-sm text-muted-foreground\">Mark done</HxButton>",
            Read("src", "Acme.Billing.Site", "Components", "NotesList.razor"), StringComparison.Ordinal);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "MarkDoneActionTests.cs");
        Assert.DoesNotContain("A_version_that_moved_on", test, StringComparison.Ordinal);
        // With no version to move on, what the change brings is the row the list gains.
        Assert.Contains("hx-post=\\\"/notes/acme/00000000-0000-0000-0000-000000000002/mark-done\\\"", test, StringComparison.Ordinal);
        Assert.Contains("private const string Answered = \"\"\"{\"id\":", test, StringComparison.Ordinal);
    }

    /// <summary>The enum --set names is written as its type's member, so the fragment imports the namespace it's declared in, a Kernel's or another.</summary>
    [Fact]
    public async Task A_set_enum_declared_in_another_namespace_is_imported_by_the_fragment()
    {
        await Live("public sealed record NoteView(Guid Id, string Text, uint Version, Acme.Billing.Contracts.States.Status Status);");
        var states = Directory.CreateDirectory(Path.Combine(App, "src", "Acme.Billing.Contracts", "States")).FullName;
        await File.WriteAllTextAsync(Path.Combine(states, "Status.cs"), "namespace Acme.Billing.Contracts.States;\n\npublic enum Status { Open, Closed }\n", Ct);
        await File.WriteAllTextAsync(Path.Combine(Notes, "SetStatus.cs"), """
            using Acme.Billing.Contracts.States;
            using Levee;

            namespace Acme.Billing.Contracts.Notes;

            [Operation("notes.status", "member", Summary = "Sets a note's status.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record SetStatus(string Tenant, Guid Id, Status Status) : IOperation<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """, Ct);

        var (code, _, error) = await Run(App, "generate", "action", "Close", "--on", "Notes", "--operation", "SetStatus", "--set", "Status=Closed");

        Assert.Equal((0, ""), (code, error));
        var action = Read("src", "Acme.Billing.Site", "Components", "Close.razor");
        Assert.StartsWith("@using Acme.Billing.Contracts.Notes\n@using Acme.Billing.Contracts.States\n@attribute", action, StringComparison.Ordinal);
        Assert.Contains("new SetStatus(Tenant, Id, Status.Closed)", action, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_action_goes_in_the_row_after_the_first()
    {
        await Live();
        await Operation("""
            [Operation("notes.pin", "member", Summary = "Pins a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record PinNote(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """, "PinNote.cs");
        Assert.Equal(0, (await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote")).Code);

        var (code, _, error) = await Run(App, "generate", "action", "Pin", "--on", "Notes", "--operation", "PinNote");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains(">Archive</HxButton>\n                <HxButton Post=\"@Pin.For(Tenant, item.Id)\"", Read("src", "Acme.Billing.Site", "Components", "NotesList.razor"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        [Operation("notes.move", "member", Summary = "Moves a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record MoveNote(string Tenant, Guid Id, Guid Board) : IOperation<Unit>;
        """, "MoveNote", "MoveNote's Guid Board is neither the page's route (string Tenant) nor a member of NoteView the row has (Guid Id, string Text, uint Version, NoteState State), so a row's button can't fill it; nothing was written. Fix: name it as NoteView does, --set Board=<YourValue> for one every row's button sends, or give it a default in MoveNote.")]
    [InlineData("""
        [Operation("notes.stamp", "member", Summary = "Stamps a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record StampNote(string Tenant, NoteState State) : IOperation<Unit>;
        """, "StampNote", "StampNote's State is filled from the row's State, a NoteState, which a button's URL doesn't carry; nothing was written. Fix: ")]
    [InlineData("""
        [Operation("notes.more", "member", Summary = "Notes.", Unscoped = true)]
        public sealed record WatchMore() : ISubscription<NoteView>;
        """, "WatchMore", "WatchMore is a subscription, which streams what changes rather than changing it; nothing was written. Fix: --operation the write each row's button sends.")]
    [InlineData("", "NoSuchNote", "Contracts declares no operation NoSuchNote; nothing was written. Fix: --operation one it declares, or write it first: dotnet levee generate operation")]
    public async Task An_operation_a_rows_button_cant_send_is_refused_with_its_fix_writing_nothing(string declared, string operation, string said)
    {
        await Live();
        await Operation(declared, "Other.cs");
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "action", "Act", "--on", "Notes", "--operation", operation);

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Theory]
    // The trial's: ExpectedVersion a positional member, implementing the interface as it's declared.
    [InlineData("""
        public sealed record ArchiveNote(string Tenant, Guid Id, uint ExpectedVersion) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            Guid IVersionedOperation<Guid>.RootId => Id;
        }
        """, "ExpectedVersion")]
    [InlineData("""
        public sealed record ArchiveNote(string Tenant, Guid Id, uint Seen) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            uint IVersionedOperation.ExpectedVersion => Seen;
            Guid IVersionedOperation<Guid>.RootId => Id;
        }
        """, "Seen")]
    [InlineData("""
        public sealed record ArchiveNote(string Tenant, Guid Id, uint Seen) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            uint IVersionedOperation.ExpectedVersion { get { return Seen; } }
            Guid IVersionedOperation<Guid>.RootId => Id;
        }
        """, "Seen")]
    [InlineData("""
        public sealed record ArchiveNote(string Tenant, Guid Id, uint Seen) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
        {
            string IScopedOperation.ScopeKey => Tenant;
            public uint ExpectedVersion => this.Seen;
            Guid IVersionedOperation<Guid>.RootId => Id;
        }
        """, "Seen")]
    // No contract: the name alone says it's the version its caller saw.
    [InlineData("""
        public sealed record ArchiveNote(string Tenant, Guid Id, uint ExpectedVersion) : IOperation<Unit>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        """, "ExpectedVersion")]
    public async Task The_version_its_caller_saw_is_the_rows_Version_whatever_the_operation_names_it(string declared, string member)
    {
        await Live();
        await Operation($"""
            [Operation("notes.archive", "member", Summary = "Archives a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            {declared}
            """);

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");

        Assert.Equal((0, ""), (code, error));
        var argument = char.ToLowerInvariant(member[0]) + member[1..];
        var action = Read("src", "Acme.Billing.Site", "Components", "Archive.razor");
        Assert.Contains($"@attribute [Fragment(\"/notes/{{tenant}}/{{id:guid}}/{{{argument}}}/archive\", Method = FragmentMethod.Post)]", action, StringComparison.Ordinal);
        Assert.Contains($"[Parameter] public uint {member} {{ get; set; }}", action, StringComparison.Ordinal);
        Assert.Contains($"var sent = await Platform.SendAsync(new ArchiveNote(Tenant, Id, {member}), ct);", action, StringComparison.Ordinal);
        Assert.Contains($"Refuse(\"{argument}\", \"This note changed since you saw it", action, StringComparison.Ordinal);
        Assert.Contains("<HxButton Post=\"@Archive.For(Tenant, item.Id, item.Version)\"", Read("src", "Acme.Billing.Site", "Components", "NotesList.razor"), StringComparison.Ordinal);
        var test = Read("tests", "Acme.Billing.BrowserTests", "Site", "ArchiveActionTests.cs");
        Assert.Contains("hx-post=\\\"/notes/acme/00000000-0000-0000-0000-000000000001/2/archive\\\"", test, StringComparison.Ordinal);
        Assert.Contains("A_version_that_moved_on_answers_the_row_as_it_is_now_and_why_nothing_was_done", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_set_of_the_version_its_caller_saw_is_refused_as_no_readers_however_the_operation_names_it()
    {
        await Live();
        await Operation("""
            [Operation("notes.archive", "member", Summary = "Archives a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record ArchiveNote(string Tenant, Guid Id, uint ExpectedVersion) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                Guid IVersionedOperation<Guid>.RootId => Id;
            }
            """);

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote", "--set", "ExpectedVersion=0");

        Assert.Equal(1, code);
        Assert.Contains("--set ExpectedVersion gives every row's button one version, which is no reader's; nothing was written. Fix: leave it out: "
            + "ArchiveNote is held to the version the reader saw, which the button sends from the row (NoteView's Version).", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed record NoteView(Guid Id, string Text, NoteState State);",
        "ArchiveNote is held to the version its caller saw (ExpectedVersion), which its button sends from the row, but NoteView has no uint Version; nothing was written. "
        + "Fix: add uint Version to NoteView")]
    [InlineData("public sealed record NoteView(Guid Id, string Text, int Version, NoteState State);",
        "ArchiveNote is held to the version its caller saw (ExpectedVersion), which its button sends from the row's Version, but NoteView's Version is a int, not a uint; "
        + "nothing was written. Fix: declare it uint Version in NoteView")]
    public async Task A_row_without_the_version_its_caller_saw_says_what_it_has(string view, string said)
    {
        await Live(view);
        await Operation("""
            [Operation("notes.archive", "member", Summary = "Archives a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record ArchiveNote(string Tenant, Guid Id, uint ExpectedVersion) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                Guid IVersionedOperation<Guid>.RootId => Id;
            }
            """);

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.DoesNotContain("--set", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_versioned_operation_whose_version_is_no_parameter_and_a_member_set_cant_write_are_refused_without_a_set_it_wouldnt_take()
    {
        await Live();
        await Operation("""
            [Operation("notes.archive", "member", Summary = "Archives a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record ArchiveNote(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                public uint ExpectedVersion { get; init; }
                Guid IVersionedOperation<Guid>.RootId => Id;
            }
            """);
        await Operation("""
            [Operation("notes.tag", "member", Summary = "Tags a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record TagNote(string Tenant, Guid Id, IReadOnlyList<string> Tags) : IOperation<Unit>;
            """, "TagNote.cs");

        var hidden = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");
        var tagged = await Run(App, "generate", "action", "Tag", "--on", "Notes", "--operation", "TagNote");

        Assert.Contains("ArchiveNote is an IVersionedOperation, but none of its record's parameters is the version its caller saw (ExpectedVersion), so its button can't send the row's; "
            + "nothing was written. Fix: declare it as one, uint ExpectedVersion, or map one to it: uint IVersionedOperation.ExpectedVersion => <YourVersionMember>;", hidden.Error, StringComparison.Ordinal);
        Assert.Contains("so a row's button can't fill it; nothing was written. Fix: name it as NoteView does, or give it a default in TagNote.", tagged.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_versioned_operation_whose_row_carries_no_version_is_refused_with_its_fix()
    {
        await Live("public sealed record NoteView(Guid Id, string Text, NoteState State);");

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");

        Assert.Equal(1, code);
        Assert.Contains("ArchiveNote is held to the version its caller saw (Version), which its button sends from the row, but NoteView has no uint Version; nothing was written. "
            + "Fix: add uint Version to NoteView", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("State=Gone", "--set State=Gone isn't a NoteState; nothing was written. Fix: one of Open, Done.")]
    [InlineData("Colour=Red", "--set Colour=Red names no member of MarkNote; nothing was written. Fix: --set Member=Value, one of string Tenant, Guid Id, NoteState State, uint Version.")]
    [InlineData("Version=3", "--set Version gives every row's button one version, which is no reader's; nothing was written.")]
    public async Task A_set_that_isnt_a_value_of_its_member_is_refused(string set, string said)
    {
        await Live();
        await Operation("""
            [Operation("notes.mark", "member", Summary = "Sets a note's state.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record MarkNote(string Tenant, Guid Id, NoteState State, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                string IScopedOperation.ScopeKey => Tenant;
                uint IVersionedOperation.ExpectedVersion => Version;
                Guid IVersionedOperation<Guid>.RootId => Id;
            }
            """, "MarkNote.cs");

        var (code, _, error) = await Run(App, "generate", "action", "MarkDone", "--on", "Notes", "--operation", "MarkNote", "--set", set);

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_generate_live_didnt_write_is_refused_naming_those_it_did()
    {
        await Live();

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Board", "--operation", "ArchiveNote");

        Assert.Equal(1, code);
        Assert.Contains("Acme.Billing.Site has no live page Board (Components/BoardList.razor and BoardLive.cs, as generate live writes them) whose rows a button goes on; nothing was written. Fix: --on one it has: Notes.",
            error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_twice_it_refuses_the_action_it_wrote_and_a_list_without_its_rows_shape_is_refused_too()
    {
        await Live();
        Assert.Equal(0, (await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote")).Code);
        var list = Path.Combine(App, "src", "Acme.Billing.Site", "Components", "NotesList.razor");
        await File.WriteAllTextAsync(list, (await File.ReadAllTextAsync(list, Ct)).Replace("@foreach (var item in Data)", "@foreach (var note in Data)", StringComparison.Ordinal), Ct);

        var again = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");
        var reshaped = await Run(App, "generate", "action", "Shelve", "--on", "Notes", "--operation", "ArchiveNote");

        Assert.Contains("Archive is taken in Acme.Billing.Site or its Contracts; nothing was written. Fix: name the action another way (dotnet levee generate action ArchiveNote --on Notes --operation ArchiveNote)",
            again.Error, StringComparison.Ordinal);
        Assert.Contains("src/Acme.Billing.Site/Components/NotesList.razor has no row a button goes in (an <li> inside @foreach (var item in Data), as generate live writes it); nothing was written. "
            + "Fix: put the row back in that shape, or write the button by hand, <HxButton Post=\"@Shelve.For(Tenant, item.Id, item.Version)\">Shelve</HxButton>", reshaped.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stub_that_refuses_nothing_is_refused_with_its_fix()
    {
        await Live();
        var stub = Path.Combine(App, "tests", "Acme.Billing.BrowserTests", "Webs", "StubPlatform.cs");
        await File.WriteAllTextAsync(stub, (await File.ReadAllTextAsync(stub, Ct)).Replace("public void Refuse(", "public void Fail(", StringComparison.Ordinal), Ct);
        var before = Tree();

        var (code, _, error) = await Run(App, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote");

        Assert.Equal(1, code);
        Assert.Contains("tests/Acme.Billing.BrowserTests/Webs/StubPlatform.cs refuses nothing and keeps no input, which the action's test needs; nothing was written. Fix: move it aside", error, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Its_help_says_what_it_writes()
    {
        var (code, output, _) = await Run(_dir, "generate", "action", "--help");

        Assert.Equal(0, code);
        Assert.StartsWith("Usage:\n  dotnet levee generate action <Name> --on PAGE --operation OPERATION [--set MEMBER=VALUE]... [--confirm QUESTION] [--web NAME]\n",
            output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("store.stale", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }
}
