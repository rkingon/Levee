namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public async Task Generate_writes_the_contract_handler_and_test_as_declared()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme", "src");

        var (code, _, error) = await Run(app, "generate", "operation", "order_lines.add", "AddOrderLine", "--access", "member", "--summary", "Adds a \"line\".",
            "--scoped-by", "Tenant", "--writes", "--idempotency", "conflicts", "--result", "OrderLineView", "--errors", "order_lines.closed, order_lines.too_many");

        Assert.Equal((0, ""), (code, error));
        var contract = Read("Acme", "src", "Acme.Contracts", "OrderLines", "AddOrderLine.cs");
        Assert.Contains("namespace Acme.Contracts.OrderLines;", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record OrderLineView();", contract, StringComparison.Ordinal);
        Assert.Contains("""[Operation("order_lines.add", "member", Summary = "Adds a \"line\".", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["order_lines.closed", "order_lines.too_many"])]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record AddOrderLine(string Tenant) : IOperation<OrderLineView>, IScopedOperation", contract, StringComparison.Ordinal);
        Assert.Contains("string IScopedOperation.ScopeKey => Tenant;", contract, StringComparison.Ordinal);
        Assert.Contains("internal sealed class AddOrderLineHandler : IOperationHandler<AddOrderLine, OrderLineView>", Read("Acme", "src", "Acme.Application", "OrderLines", "AddOrderLineHandler.cs"), StringComparison.Ordinal);
        var test = Read("Acme", "tests", "Acme.PipelineTests", "OrderLines", "AddOrderLineTests.cs");
        Assert.Contains("""Assert.Equal(("member", Effects.Write, false, false, false), (operation.Access, operation.Effects, operation.Platform, operation.Unscoped, operation.CallerScoped))""", test, StringComparison.Ordinal);
        // Sent, and each code asserted on its send, so the build holds both (LEVEE127): red until what's sent, as whom, is written.
        Assert.Contains("""var result = await Dispatcher.SendAsync(new AddOrderLine(Unwritten<string>("the Tenant it's sent in")), Unwritten<Principal>("a caller its access policy admits"), Ct);""", test, StringComparison.Ordinal);
        Assert.Contains("""Outcomes.Failed(result, Unwritten<ErrorKind>("the kind order_lines.too_many is failed with"), "order_lines.too_many");""", test, StringComparison.Ordinal);
        Assert.Contains("public async Task Fails_OrderLinesClosed()", test, StringComparison.Ordinal);
        // The fixture is the run's, so the class joins no collection and runs beside the others.
        Assert.DoesNotContain("[Collection(", test, StringComparison.Ordinal);

        // A second operation answering with the same view reuses it.
        var (again, _, _) = await Run(app, "generate", "operation", "order_lines.get", "GetOrderLine", "--access", "member", "--summary", "One line.",
            "--scoped-by", "Tenant", "--result", "OrderLineView");
        Assert.Equal(0, again);
        Assert.DoesNotContain("record OrderLineView", Read("Acme", "src", "Acme.Contracts", "OrderLines", "GetOrderLine.cs"), StringComparison.Ordinal);
        // From another area, it's named by its own.
        await Run(app, "generate", "operation", "orders.last_line", "LastLine", "--access", "member", "--summary", "The last line.",
            "--scoped-by", "Tenant", "--result", "OrderLineView");
        Assert.Contains("using Acme.Contracts.OrderLines;", Read("Acme", "src", "Acme.Contracts", "Orders", "LastLine.cs"), StringComparison.Ordinal);
        Assert.Contains("using Acme.Contracts.OrderLines;", Read("Acme", "src", "Acme.Application", "Orders", "LastLineHandler.cs"), StringComparison.Ordinal);
        await Run(app, "generate", "operation", "orders.notes", "OrderNotes", "--access", "member", "--summary", "Two\nlines.", "--scoped-by", "Tenant");
        Assert.Contains("Summary = \"Two\\nlines.\"", Read("Acme", "src", "Acme.Contracts", "Orders", "OrderNotes.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_in_an_app_whose_fixture_is_a_collections_writes_its_test_into_that_collection()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        // The fixture as an app made before its fixture was the run's still declares it.
        var fixture = Path.Combine(_dir, "Acme", "tests", "Acme.PipelineTests", "PipelineFixture.cs");
        File.WriteAllText(fixture, File.ReadAllText(fixture).Replace("[assembly: AssemblyFixture(typeof(PipelineFixture))]\n", "", StringComparison.Ordinal)
            + "\n[CollectionDefinition(PipelineFixture.Name)]\npublic sealed class Pipeline : ICollectionFixture<PipelineFixture>;\n");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme", "src"), "generate", "operation", "orders.count", "CountOrders", "--access", "member",
            "--summary", "Counts orders.", "--scoped-by", "Tenant", "--result", "int");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("[Collection(PipelineFixture.Name)]\npublic sealed class CountOrdersTests(PipelineFixture pipeline)",
            Read("Acme", "tests", "Acme.PipelineTests", "Orders", "CountOrdersTests.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_into_a_folder_that_wasnt_there_touches_each_project_it_wrote_into_for_a_running_watch_writing_none()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");
        string[] projects = ["Acme.Contracts", "Acme.Application"];
        var longAgo = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var before = projects.ToDictionary(p => p, p => File.ReadAllBytes(Path.Combine(app, "src", p, $"{p}.csproj")));
        foreach (var project in projects)
        {
            File.SetLastWriteTimeUtc(Path.Combine(app, "src", project, $"{project}.csproj"), longAgo);
        }

        // Health is there already: a watch sees a file written into it, so its projects are left alone.
        Assert.Equal(0, (await Run(app, "generate", "operation", "health.other", "Other", "--access", "anyone", "--unscoped", "--summary", "Other.")).Code);
        Assert.All(projects, p => Assert.Equal(longAgo, File.GetLastWriteTimeUtc(Path.Combine(app, "src", p, $"{p}.csproj"))));

        // Read-only, so a write of their contents, which would lose an edit saved meanwhile, fails the command.
        foreach (var project in projects)
        {
            File.SetAttributes(Path.Combine(app, "src", project, $"{project}.csproj"), FileAttributes.ReadOnly);
        }
        var (code, _, error) = await Run(app, "generate", "operation", "billing.charge", "Charge", "--access", "anyone", "--unscoped", "--summary", "Charges.");
        foreach (var project in projects)
        {
            File.SetAttributes(Path.Combine(app, "src", project, $"{project}.csproj"), FileAttributes.Normal);
        }

        Assert.True(code == 0, error);
        Assert.All(projects, p =>
        {
            var csproj = Path.Combine(app, "src", p, $"{p}.csproj");
            Assert.True(File.GetLastWriteTimeUtc(csproj) > longAgo, $"{p} wasn't touched.");
            Assert.Equal(before[p], File.ReadAllBytes(csproj));
        });
    }

    [Fact]
    public async Task Generate_refuses_a_name_the_scaffolds_analyzers_refuse_as_a_keyword_and_writes_nothing()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (area, _, areaError) = await Run(app, "generate", "operation", "me.who", "WhoAmI", "--access", "member", "--summary", "Who calls.", "--unscoped");
        var (type, _, typeError) = await Run(app, "generate", "operation", "callers.next", "Next", "--access", "member", "--summary", "The next.", "--unscoped");
        var (result, _, resultError) = await Run(app, "generate", "operation", "callers.me", "WhoAmI", "--access", "member", "--summary", "Who calls.",
            "--unscoped", "--result", "Me");
        var (fine, _, fineError) = await Run(app, "generate", "operation", "callers.me", "WhoAmI", "--access", "member", "--summary", "Who calls.",
            "--unscoped", "--result", "CallerView");

        Assert.NotEqual(0, area);
        Assert.Contains("the namespace Acme.Contracts.Me, and Me is a keyword", areaError, StringComparison.Ordinal);
        Assert.Contains("Fix: name it for the area it's about, <your_area>.who.", areaError, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(app, "src", "Acme.Contracts", "Me")));
        Assert.NotEqual(0, type);
        Assert.Contains("Next is a keyword", typeError, StringComparison.Ordinal);
        Assert.NotEqual(0, result);
        Assert.Contains("--result Me is a keyword", resultError, StringComparison.Ordinal);
        Assert.Contains("Fix: name it for what it holds, --result MeView.", resultError, StringComparison.Ordinal);
        Assert.Equal((0, ""), (fine, fineError));
        // C#'s lowercase words aren't, nor one CA1716 leaves out.
        var (near, _, nearError) = await Run(app, "generate", "operation", "events.unsafe", "Unsafe", "--access", "member", "--summary", "Near.",
            "--unscoped", "--result", "Variant");
        Assert.Equal((0, ""), (near, nearError));
    }

    [Fact]
    public async Task Generate_answers_with_a_generic_of_the_apps_types_declaring_only_what_isnt_there()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "notes.list", "ListNotes", "--access", "member", "--summary", "A tenant's notes.",
            "--scoped-by", "Tenant", "--result", "IReadOnlyList<NoteView>");
        var (again, _, _) = await Run(app, "generate", "operation", "authors.notes", "AuthorNotes", "--access", "member", "--summary", "Each author's notes.",
            "--scoped-by", "Tenant", "--result", "IReadOnlyDictionary<Guid, IReadOnlyList<NoteView>>");

        Assert.True((code, again) == (0, 0), error);
        var contract = Read("Acme", "src", "Acme.Contracts", "Notes", "ListNotes.cs");
        Assert.Contains("public sealed record NoteView();", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("record IReadOnlyList", contract, StringComparison.Ordinal);
        Assert.Contains("IOperationHandler<ListNotes, IReadOnlyList<NoteView>>", Read("Acme", "src", "Acme.Application", "Notes", "ListNotesHandler.cs"), StringComparison.Ordinal);
        var other = Read("Acme", "src", "Acme.Contracts", "Authors", "AuthorNotes.cs");
        Assert.DoesNotContain("record ", other.Replace("public sealed record AuthorNotes", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("using Acme.Contracts.Notes;", other, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IReadOnlyList<")]
    [InlineData("List<NoteView>>")]
    [InlineData("IReadOnlyList<NoteView,>")]
    [InlineData("noteView")]
    [InlineData("Product View")]
    [InlineData("IReadOnlyList<noteView>")]
    [InlineData("object")]
    [InlineData("nint")]
    [InlineData("int<int>")]
    [InlineData("int??")]
    [InlineData("List<NoteView>??")]
    public void A_result_that_isnt_a_type_is_refused(string result) => Assert.Null(Levee.Cli.GenerateOperation.ResultNames(result));

    [Theory]
    [InlineData("int")]
    [InlineData("string?")]
    [InlineData("Nullable<int>")]
    [InlineData("IReadOnlyList<long>")]
    [InlineData("IReadOnlyDictionary<string, decimal?>")]
    [InlineData("List<NoteView>?")]
    public void A_result_may_name_a_scalar_by_its_keyword(string result) => Assert.NotNull(Levee.Cli.GenerateOperation.ResultNames(result));

    [Fact]
    public async Task Generate_answers_with_a_scalar_named_by_its_keyword_declaring_nothing()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "invoices.count", "CountInvoices", "--access", "member", "--summary", "How many invoices a tenant has.",
            "--scoped-by", "Tenant", "--result", "int");

        Assert.Equal((0, ""), (code, error));
        var contract = Read("Acme", "src", "Acme.Contracts", "Invoices", "CountInvoices.cs");
        Assert.Contains("public sealed record CountInvoices(string Tenant) : IOperation<int>, IScopedOperation", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("record int", contract, StringComparison.Ordinal);
        Assert.Contains("IOperationHandler<CountInvoices, int>", Read("Acme", "src", "Acme.Application", "Invoices", "CountInvoicesHandler.cs"), StringComparison.Ordinal);
    }

    /// <summary>Levee's types are told by name and arity, as C# tells them: <c>FeedPage</c> is the app's, <c>FeedPage&lt;T&gt;</c> Levee's.</summary>
    [Fact]
    public async Task Generate_answers_with_Levees_own_type_declaring_none_of_the_apps_beside_it()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "sign_in.decide", "DecideSignIn", "--access", "sign-in", "--summary", "Decides who signs in.",
            "--unscoped", "--result", "SignInAs");
        var (page, _, pageError) = await Run(app, "generate", "operation", "feeds.page", "PageFeed", "--access", "member", "--summary", "A page of the feed.",
            "--unscoped", "--result", "FeedPage");
        var (rows, _, rowsError) = await Run(app, "generate", "operation", "notes.feed", "FeedNotes", "--access", "member", "--summary", "A page of notes.",
            "--unscoped", "--result", "FeedPage<NoteRow>");

        Assert.Equal((0, "", 0, "", 0, ""), (code, error, page, pageError, rows, rowsError));
        var contract = Read("Acme", "src", "Acme.Contracts", "SignIn", "DecideSignIn.cs");
        Assert.Contains(": IOperation<SignInAs>", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("record SignInAs", contract, StringComparison.Ordinal);
        var own = Read("Acme", "src", "Acme.Contracts", "Feeds", "PageFeed.cs");
        Assert.Contains(": IOperation<FeedPage>", own, StringComparison.Ordinal);
        Assert.Contains("public sealed record FeedPage();", own, StringComparison.Ordinal);
        var levees = Read("Acme", "src", "Acme.Contracts", "Notes", "FeedNotes.cs");
        Assert.Contains(": IOperation<FeedPage<NoteRow>>", levees, StringComparison.Ordinal);
        Assert.Contains("public sealed record NoteRow();", levees, StringComparison.Ordinal);
        Assert.DoesNotContain("record FeedPage", levees, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generic of the app's is found by its arity, and one the app doesn't declare is refused before anything's written: the
    /// generator declares a record with no type parameters, which the contract couldn't name with arguments (CS0308).
    /// </summary>
    [Fact]
    public async Task Generate_finds_the_apps_generic_by_arity_and_refuses_one_it_cant_declare()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");
        var contracts = Path.Combine(app, "src", "Acme.Contracts");
        File.WriteAllText(Path.Combine(contracts, "Pairs.cs"), "namespace Acme.Contracts;\n\npublic sealed record Pair(string Left);\n");

        var (unknown, _, unknownError) = await Run(app, "generate", "operation", "feeds.page", "PageFeed", "--access", "member", "--summary", "A page of the feed.",
            "--unscoped", "--result", "FeedPage<int,string>");
        var (other, _, otherError) = await Run(app, "generate", "operation", "pairs.get", "GetPair", "--access", "member", "--summary", "A pair.",
            "--unscoped", "--result", "Pair<int>");

        Assert.Equal((1, 1), (unknown, other));
        Assert.Contains("--result FeedPage<int,string> names FeedPage with 2 type arguments, which the Contracts project doesn't declare", unknownError, StringComparison.Ordinal);
        Assert.Contains("Fix: declare it in the Contracts project first, public sealed record FeedPage<T1, T2>(<YourMembers>);", unknownError, StringComparison.Ordinal);
        Assert.Contains("public sealed record Pair<T>(<YourMembers>);", otherError, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(contracts, "Feeds")));
        Assert.False(Directory.Exists(Path.Combine(contracts, "Pairs")));

        File.WriteAllText(Path.Combine(contracts, "FeedPages.cs"), "namespace Acme.Contracts.Paging;\n\npublic sealed record FeedPage<TItem, TCursor>(TItem Item, TCursor Cursor);\n");
        var (declared, _, declaredError) = await Run(app, "generate", "operation", "feeds.page", "PageFeed", "--access", "member", "--summary", "A page of the feed.",
            "--unscoped", "--result", "FeedPage<int,string>");

        Assert.Equal((0, ""), (declared, declaredError));
        var contract = Read("Acme", "src", "Acme.Contracts", "Feeds", "PageFeed.cs");
        Assert.Contains(": IOperation<FeedPage<int,string>>", contract, StringComparison.Ordinal);
        Assert.Contains("using Acme.Contracts.Paging;", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("record FeedPage", contract, StringComparison.Ordinal);
    }

    /// <summary>The namespace is the operation name's: a dotted type is refused with the name alone to write.</summary>
    [Fact]
    public async Task Generate_refuses_a_dotted_type_saying_its_namespace_is_the_operation_names()
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "reports.create", "Reports.CreateReport", "--access", "member",
            "--summary", "Creates a report.", "--unscoped");

        Assert.Equal(1, code);
        Assert.Contains("the type's namespace comes from the operation name's prefix (reports.create puts it in each project's Reports namespace)", error, StringComparison.Ordinal);
        Assert.Contains("Fix: dotnet levee generate operation reports.create CreateReport ...", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_a_subscription_its_handler_watching_reading_then_following()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        var app = Path.Combine(_dir, "Acme");

        var (code, _, error) = await Run(app, "generate", "operation", "notes.watch", "WatchNotes", "--access", "member", "--summary", "A tenant's notes, then each as it changes.",
            "--scoped-by", "Tenant", "--subscription", "--result", "NoteView");

        Assert.True(code == 0, error);
        var contract = Read("Acme", "src", "Acme.Contracts", "Notes", "WatchNotes.cs");
        Assert.Contains("""[Operation("notes.watch", "member", Summary = "A tenant's notes, then each as it changes.")]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation", contract, StringComparison.Ordinal);
        var handler = Read("Acme", "src", "Acme.Application", "Notes", "WatchNotesHandler.cs");
        Assert.Contains("internal sealed class WatchNotesHandler(IChangeSignals signals) : ISubscriptionHandler<WatchNotes, NoteView>", handler, StringComparison.Ordinal);
        Assert.Contains("public async IAsyncEnumerable<NoteView> SubscribeAsync(WatchNotes subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)", handler, StringComparison.Ordinal);
        Assert.True(handler.IndexOf("signals.WatchAsync(\"notes.changed\", ct)", StringComparison.Ordinal) < handler.IndexOf("ReadAsync(subscription, null", StringComparison.Ordinal), handler);
        Assert.Contains("await foreach (var change in changes.WithCancellation(ct))", handler, StringComparison.Ordinal);
        Assert.Contains("ReadAsync(subscription, change.Key, context, ct)", handler, StringComparison.Ordinal);
        var test = Read("Acme", "tests", "Acme.PipelineTests", "Notes", "WatchNotesTests.cs");
        Assert.Contains("Effects.Read", test, StringComparison.Ordinal);
        // Opened and read once under a deadline: an open that succeeds before its handler runs proves nothing alone.
        Assert.Contains("await Dispatcher.SubscribeAsync(new WatchNotes(", test, StringComparison.Ordinal);
        Assert.Contains("Assert.True(await items.MoveNextAsync());", test, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--writes", "--idempotency", "none", "--result", "NoteView")]
    [InlineData("--result", "IReadOnlyList<NoteView>")]
    [InlineData("--result", "NoteView", "--errors", "notes.gone")]
    [InlineData]
    public async Task Generate_refuses_a_subscription_that_writes_streams_a_list_declares_codes_or_names_no_item(params string[] options)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), ["generate", "operation", "notes.watch", "WatchNotes", "--access", "member", "--summary", "s",
            "--scoped-by", "Tenant", "--subscription", .. options]);

        Assert.Equal(1, code);
        Assert.NotEmpty(error);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme", "src", "Acme.Contracts", "Notes")));
    }

    [Fact]
    public async Task Generate_a_platform_read()
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, _) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "tenants.list", "ListTenants", "--access", "admin", "--summary", "Every tenant.", "--platform");

        Assert.Equal(0, code);
        var contract = Read("Acme", "src", "Acme.Contracts", "Tenants", "ListTenants.cs");
        Assert.Contains("""[Operation("tenants.list", "admin", Summary = "Every tenant.", Platform = true)]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record ListTenants() : IOperation<Unit>;", contract, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_at_a_parents_level_its_input_naming_the_parent()
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "organizations.grant", "GrantOrganizationMember", "--access", "owner",
            "--summary", "Changes a member's role in the organization.", "--parent-by", "Organization", "--writes", "--idempotency", "idempotent");

        Assert.True(code == 0, error);
        var contract = Read("Acme", "src", "Acme.Contracts", "Organizations", "GrantOrganizationMember.cs");
        Assert.Contains("""[Operation("organizations.grant", "owner", Summary = "Changes a member's role in the organization.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Level = ScopeLevel.Parent)]""", contract, StringComparison.Ordinal);
        Assert.Contains("public sealed record GrantOrganizationMember(string Organization) : IOperation<Unit>, IParentScopedOperation", contract, StringComparison.Ordinal);
        Assert.Contains("string IParentScopedOperation.ParentKey => Organization;", contract, StringComparison.Ordinal);
        var test = Read("Acme", "tests", "Acme.PipelineTests", "Organizations", "GrantOrganizationMemberTests.cs");
        Assert.Contains("Assert.Equal(ScopeLevel.Parent, operation.Level);", test, StringComparison.Ordinal);
        Assert.Contains("""new GrantOrganizationMember(Unwritten<string>("the Organization it's sent in"))""", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_refuses_a_subscription_at_a_parents_level_as_LEVEE124_would()
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "organizations.watch", "WatchOrganization", "--access", "member",
            "--summary", "s", "--parent-by", "Organization", "--subscription", "--result", "OrganizationView");

        Assert.Equal(1, code);
        Assert.Contains("LEVEE124", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme", "src", "Acme.Contracts", "Organizations")));
    }

    [Theory]
    [InlineData("--unscoped", "Unscoped = true")]
    [InlineData("--caller-scoped", "CallerScoped = true")]
    public async Task Generate_in_no_scope_or_the_callers(string flag, string declared)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), "generate", "operation", "status.read", "ReadStatus", "--access", "anyone", "--summary", "The status.", flag);

        Assert.True(code == 0, error);
        Assert.Contains($"Summary = \"The status.\", {declared})]", Read("Acme", "src", "Acme.Contracts", "Status", "ReadStatus.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--summary", "s", "--unscoped", "--platform")]
    [InlineData("--summary", "s", "--writes", "--idempotency", "none")]
    [InlineData("--summary", "s", "--platform", "--scoped-by", "Tenant")]
    [InlineData("--summary", "s", "--parent-by", "Organization", "--scoped-by", "Tenant")]
    [InlineData("--summary", "s", "--parent-by", "organization id")]
    [InlineData("--summary", "s", "--platform", "--writes")]
    [InlineData("--summary", "s", "--platform", "--idempotency", "none")]
    [InlineData("--summary", "s", "--platform", "--writes", "--idempotency", "maybe")]
    [InlineData("--platform")]
    [InlineData("--summary", "s", "--platform", "--errors", "Notes Closed")]
    public async Task Generate_asks_for_what_the_build_would_refuse(params string[] options)
    {
        await Run(_dir, "new", "Acme", "--no-build");

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), ["generate", "operation", "notes.create", "CreateNote", "--access", "member", .. options]);

        Assert.Equal(1, code);
        Assert.NotEmpty(error);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme", "src", "Acme.Contracts", "Notes")));
    }

    [Fact]
    public async Task Generate_never_overwrites()
    {
        await Run(_dir, "new", "Acme", "--no-build");
        string[] generate = ["generate", "operation", "notes.list", "ListNotes", "--access", "member", "--summary", "s", "--platform"];
        await Run(Path.Combine(_dir, "Acme"), generate);
        var handler = Path.Combine(_dir, "Acme", "src", "Acme.Application", "Notes", "ListNotesHandler.cs");
        await File.WriteAllTextAsync(handler, "// written", TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(Path.Combine(_dir, "Acme"), generate);

        Assert.Equal(1, code);
        Assert.Contains("already exists", error, StringComparison.Ordinal);
        Assert.Equal("// written", await File.ReadAllTextAsync(handler, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Generate_needs_an_app()
    {
        Assert.Equal(1, (await Run(_dir, "generate", "operation", "notes.list", "ListNotes", "--access", "a", "--summary", "s", "--platform")).Code);
    }
}
