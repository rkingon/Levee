using System.Text.RegularExpressions;
using Levee.Cli;

namespace Levee.Cli.Tests;

/// <summary>
/// The brief is read from the code, so what holds it is the code: a public interface or attribute ships with a brief or a
/// reason it has none, and every doc a brief names is a heading that exists.
/// </summary>
public sealed class BriefTests
{
    /// <summary>Written with a briefed type, whose shape names it.</summary>
    private static readonly Dictionary<string, string> PartOf = new(StringComparer.Ordinal)
    {
        ["Levee.IOperation<TResult>"] = "Levee.OperationAttribute",
        ["Levee.IOperationHandler<TOperation, TResult>"] = "Levee.OperationAttribute",
        ["Levee.ISubscriptionHandler<TSubscription, TItem>"] = "Levee.ISubscription<TItem>",
        ["Levee.IRepository<TAggregate>"] = "Levee.IAggregateRoot",
        ["Levee.AdapterAttribute"] = "Levee.PortAttribute",
        ["Levee.RefusesAttribute"] = "Levee.IAccessPolicy",
        ["Levee.CredentialAttribute"] = "Levee.Sealed<TCredential>",
        ["Levee.ICredentialOpenings"] = "Levee.Sealed<TCredential>",
        ["Levee.IAccessLimitedPrincipal"] = "Levee.IApiKeys",
        ["Levee.IDelegatePrincipal"] = "Levee.IConsents",
        ["Levee.IHeldOperation"] = "Levee.IHeldPrincipal",
        ["Levee.ISessionPrincipal"] = "Levee.Http.AuthorizationCode<TClient>",
        ["Levee.IVerifiedAddresses"] = "Levee.IInvitations",
        ["Levee.IPlans"] = "Levee.PlanAttribute",
        ["Levee.GatedAttribute"] = "Levee.FlagAttribute",
        ["Levee.IFlags"] = "Levee.FlagAttribute",
        ["Levee.IInboundHook<TRecord>"] = "Levee.IInboundPoll<TRecord>",
        ["Levee.Identity.IGuestAttestation"] = "Levee.Identity.LeveeIdentitySetup",
        ["Levee.Identity.IFirstPartyAttestation"] = "Levee.Identity.LeveeIdentitySetup",
        ["Levee.Http.StandInAttribute"] = "Levee.Http.DevUses",
    };

    private const string Generated = "The generator's to write on the assembly it builds; written by hand, LEVEE020 refuses it.";

    /// <summary>Public, and no shape of an app's own.</summary>
    private static readonly Dictionary<string, string> Unbriefed = new(StringComparer.Ordinal)
    {
        ["Levee.IOperation"] = "The base IOperation<TResult> and ISubscription<TItem> share, for code over any operation (a request a policy is asked about, a job's input); an app declares one of those.",
        ["Levee.IVersionedOperation"] = "The base IVersionedOperation<TId> shares, which an app implements beside it.",
        ["Levee.LeveeRoleAttribute"] = Generated,
        ["Levee.LeveeRegistrationAttribute"] = Generated,
        ["Levee.LeveeHandlesAttribute"] = Generated,
        ["Levee.LeveeAdaptsAttribute"] = Generated,
        ["Levee.LeveeRefusesAttribute"] = Generated,
        ["Levee.LeveeTakesAttribute"] = Generated,
        ["Levee.LeveeMapsAttribute"] = Generated,
        ["Levee.LeveeSentAttribute"] = Generated,
        ["Levee.LeveeAssertedAttribute"] = Generated,
        ["Levee.LeveeAnsweredAttribute"] = Generated,
        ["Levee.LeveeContractAttribute"] = Generated,
        ["Levee.LeveeEventAttribute"] = Generated,
        ["Levee.LeveeProcessAttribute"] = Generated,
        ["Levee.LeveeServesAttribute"] = Generated,
        ["Levee.LeveeHeldSecretAttribute"] = Generated,
        ["Levee.LeveeSettingsAttribute"] = Generated,
        ["Levee.LeveeCredentialAttribute"] = Generated,
        ["Levee.EntityFrameworkCore.LeveeModuleModelAttribute"] = Generated,
        ["Levee.EntityFrameworkCore.LeveeMapsModuleAttribute"] = Generated,
        ["Levee.LeveeComposedModuleAttribute"] = Generated,
        ["Levee.EntityFrameworkCore.LeveeComposesModuleAttribute"] = Generated,
        ["Levee.LeveeModuleHostAttribute"] = "Written by Levee's own packages, each declaring the module whose Host side it is; a Host references one, and writing it is LEVEE020's to refuse.",
        ["Levee.LeveeModuleAttribute"] = "Written by Levee's own packages, each declaring the module it holds; an app composes one by referencing it, and writing it is LEVEE020's to refuse.",
    };

    private static readonly IReadOnlyList<Brief.PublicType> Types = Brief.Types();

    [Fact]
    public void Every_public_interface_and_attribute_has_a_brief_or_a_reason_it_has_none()
    {
        Assert.Empty(Uncovered(Declared(), Types, PartOf, Unbriefed));
    }

    [Fact]
    public void An_unbriefed_shape_a_stale_reason_and_a_companion_its_brief_doesnt_name_all_fail()
    {
        Brief.PublicType Type(string name, bool briefed = false, string shape = "A shape.", string? display = null, string need = "A need") =>
            new(name, display ?? name, IsInterface: true, IsAttribute: false, briefed ? [new(need, display ?? name, shape, "LEVEE001", $"`{display ?? name}`")] : []);
        var types = new[]
        {
            Type("Levee.INew"),
            Type("Levee.IOwner", briefed: true, shape: "Takes nothing else."),
            Type("Levee.ICompanion"),
            Type("Levee.IBriefed", briefed: true),
            // IOperationHandler names a handler, not IOperation<TResult>: a name is matched whole.
            Type("Levee.IHandled", briefed: true, shape: "A record handled by one IOperationHandler.", display: "IHandled"),
            Type("Levee.IOperation<TResult>", display: "IOperation<TResult>"),
            Type("Levee.IBlank", briefed: true, need: " "),
        };

        var problems = Uncovered(
            ["Levee.INew", "Levee.IOwner", "Levee.ICompanion", "Levee.IBriefed", "Levee.IUnshipped", "Levee.IHandled", "Levee.IOperation<TResult>", "Levee.IBlank"],
            types,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Levee.ICompanion"] = "Levee.IOwner", ["Levee.IOperation<TResult>"] = "Levee.IHandled" },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Levee.IBriefed"] = "No longer true.", ["Levee.IGone"] = "Removed." });

        Assert.Equal(7, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("Levee.IOperation<TResult> is part of Levee.IHandled's shape, which doesn't name it (IOperation)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IBlank has a [Brief] with no need, shape or doc", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.INew has no [Brief]", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.ICompanion is part of Levee.IOwner's shape, which doesn't name it", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IBriefed has a [Brief] and a reason it has none", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IGone is exempted but isn't", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IUnshipped is in a PublicAPI file but in no package the tool ships", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_doc_a_brief_names_is_a_heading_that_exists()
    {
        Assert.Empty(MissingDocs(Brief.Shapes(Types)));
    }

    [Fact]
    public void A_doc_naming_no_page_no_heading_or_no_rule_fails()
    {
        Brief.Shape Shape(string doc) => new("A need", "IShape", "A shape.", doc, "`IShape`");

        var problems = MissingDocs([
            Shape("docs/jobs.md#Scheduled work"),
            // docs/README.md is the repository's index, not a page the tool ships.
            Shape("docs/README.md"),
            Shape("docs/jobs.md#Nightly work"),
            Shape("docs/cron.md"),
            Shape("LEVEE999"),
            Shape("docs/rules.md#LEVEE001: Every Levee project declares its role"),
        ]);

        Assert.Equal(5, problems.Count);
        Assert.Contains(problems, p => p.Contains("`dotnet levee docs readme` is no page the tool ships", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("`dotnet levee docs jobs#nightly-work`: jobs has no heading there", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("`dotnet levee docs cron` is no page the tool ships", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("LEVEE999 is no rule", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("`dotnet levee docs rules#levee001-every-levee-project-declares-its-role` is no page the tool ships", StringComparison.Ordinal));
    }

    [Fact]
    public void A_doc_is_printed_by_the_tool_it_ships_in()
    {
        Assert.Equal("`dotnet levee docs reference/needs#a-live-screen`", Brief.Where("docs/reference/needs.md#A live screen"));
        Assert.Contains("### A live screen", Docs.Read("reference/needs#a-live-screen"), StringComparison.Ordinal);
    }

    private static async Task<string> BriefAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(["brief", .. args], output, error, Path.GetTempPath(), ct: TestContext.Current.CancellationToken);
        Assert.Equal((0, ""), (code, error.ToString()));
        return output.ToString();
    }

    /// <summary>The index's rows: every line after the command they're fetched with, the last of the brief.</summary>
    private static string[] Rows(string brief) => brief[(brief.IndexOf("its name as its row begins.\n\n", StringComparison.Ordinal) + "its name as its row begins.\n\n".Length)..].TrimEnd('\n').Split('\n');

    /// <summary>The name a row begins with, which <c>--need</c> fetches its need by.</summary>
    private static string NameIn(string row) => Regex.Match(row, @"^- (\S+) → ").Groups[1].Value;

    [Fact]
    public async Task Each_need_names_its_shape_and_doc_in_the_entry_its_rows_command_prints()
    {
        var brief = await BriefAsync();

        Assert.StartsWith($"# Levee {Levee.Cli.Cli.Version}: an agent's brief", brief, StringComparison.Ordinal);
        // An alpha.3 trial's agent hand-built an outbox and a hosted loop: each of these has its shape.
        foreach (var (need, shape, doc) in new[]
        {
            ("An edit two people may make at once", "- `IVersionedOperation<TId>`: ", "`dotnet levee explain LEVEE114`"),
            ("Work after a commit", "- `IJobs`: A job: IJobs.EnqueueAsync", "`dotnet levee docs jobs#committed-together`"),
            ("A nightly run over thousands of rows", "- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob", "`dotnet levee docs jobs#scheduled-work`"),
            ("A record that outlives the operation's rollback", "- `Dispatcher`: An internal operation", "`dotnet levee docs operations#a-record-that-outlives-its-operations-rollback`"),
            ("A live screen", "- `ISubscription<TItem>`: ", "`dotnet levee docs subscriptions#the-subscription`"),
            ("A vendor's API over HTTP", "- `[Provider]`: ", "`dotnet levee docs providers#the-typed-client`"),
            ("A vendor's API over HTTP", "- `dotnet levee generate adapter`: ", "`dotnet levee docs providers#scaffolding-an-adapter`"),
            ("Who changed a record, and when", "- `IAggregateHistory`: ", "`dotnet levee docs postgres#history`"),
            // A workflow's shape is briefed on its command: the old scaffold's AGENTS.md said it, and nothing else did.
            ("A change to an operation clients or queued jobs were built against", "- `dotnet levee diff`: Keep the old shape beside the new", "`dotnet levee docs clients#what-strands-whom`"),
            ("Seeing what the platform serves", "- `dotnet levee catalog`: ", "`dotnet levee docs clients#whats-in-it`"),
            // Dropped in 0.14.0 so the brief fit one read.
            ("A module of the app's own whose records are tables in the app's database", "- `[ModuleModel]`: In the module's Adapters", "`dotnet levee docs postgres#a-modules-tables`"),
            ("Signing people in, in production", "- `ExternalScheme`: A [Credential] record", "`dotnet levee docs sign-in#its-client-secret`"),
        })
        {
            var entry = await BriefAsync("--need", NameIn(Rows(brief).First(r => r.StartsWith($"- {Brief.Anchor(need)}", StringComparison.Ordinal))));
            var line = Assert.Single(entry.Split('\n'), l => l.StartsWith(shape, StringComparison.Ordinal));
            Assert.EndsWith($" ({doc})", line, StringComparison.Ordinal);
        }
        // A need two shapes meet is one entry.
        var live = await BriefAsync("--need", "a-live-screen");
        Assert.Single(live.Split('\n'), l => l == "## A live screen");
        Assert.Contains("\n- `IChangeSignals`: ", live, StringComparison.Ordinal);
        Assert.Contains("`dotnet levee explain LEVEEnnn` has", brief, StringComparison.Ordinal);
        var every = Brief.Entries(Brief.Shapes(Types), [.. Brief.Names(Brief.Needs(Brief.Shapes(Types))).Values]);
        Assert.Contains("record the change with `dotnet levee catalog --write`, in the same change", every, StringComparison.Ordinal);
        Assert.Contains("A result carrying a [Secret] isn't kept, so its repeat answers idempotency.replayed.", every, StringComparison.Ordinal);
        foreach (var text in new[] { brief, every })
        {
            Assert.DoesNotContain("{{", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("- Fix: ", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_first_read_ends_at_the_index_each_need_a_line_of_what_to_write_and_the_command_printing_its_entry()
    {
        var brief = await BriefAsync();
        var shapes = Brief.Shapes(Types);
        var needs = Brief.Needs(shapes);
        var names = Brief.Names(needs);

        Assert.Contains("\n## Index\n\nA need's entry: `dotnet levee brief --need <name>`, its name as its row begins.\n\n- ", brief, StringComparison.Ordinal);
        Assert.Equal(
            needs.Select(n => $"- {names[n.Key]} → {string.Join("; ", Brief.Index(n))}").Order(StringComparer.Ordinal),
            Rows(brief));
        Assert.Single(brief.Split('\n'), l => l.StartsWith("## ", StringComparison.Ordinal));
        Assert.DoesNotContain(brief.Split('\n'), l => l.StartsWith("### ", StringComparison.Ordinal));
        // What every need sits in is pointed to, above the index, at a section the tool prints.
        foreach (var held in Brief.Held)
        {
            var where = Brief.Where(held);
            Assert.Contains(where, brief[..brief.IndexOf("\n## Index\n", StringComparison.Ordinal)], StringComparison.Ordinal);
            Assert.NotEmpty(Docs.Read(where.Trim('`')["dotnet levee docs ".Length..]));
        }
        // No entry is printed whole: a shape's text is its entry's.
        Assert.DoesNotContain(shapes, s => brief.Contains(s.Text, StringComparison.Ordinal));
        // A row names what to write, so two needs with the same row (two of [ProviderAction]'s) say nothing apart.
        var labels = needs.Select(n => string.Join("; ", n.Select(s => s.Index))).ToList();
        Assert.Equal(labels.Count, labels.Distinct(StringComparer.Ordinal).Count());
        foreach (var (need, writes) in new[]
        {
            ("A vendor call that acts once per send the app decides on", "`[ProviderAction(\"name\", Acts.ByKey)]` keyed `WithIdempotencyKey(sendId)`"),
            ("A vendor call that's billed per request", "`[ProviderAction(..., Billed = true)]`"),
            ("Work after a commit", "`AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()`"),
            ("Agents calling the platform's operations as tools", "`.WithLeveeOperations()`"),
            ("A record that outlives the operation's rollback", "an internal operation a Composition class sends through the `Dispatcher`"),
            ("A vendor call that's billed per request, and a record of each", "Levee.Http records each billed send itself"),
            ("A check that needs the database", "in Application over a port, registered by Composition"),
        })
        {
            Assert.Contains(writes, Assert.Single(Rows(brief), l => l.StartsWith($"- {Brief.Anchor(need)}", StringComparison.Ordinal)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_need_Levee_ships_is_named_by_its_heading_on_the_needs_page()
    {
        var names = Brief.Names(Brief.Needs(Brief.Shapes(Types)));

        Assert.Equal(names.Count, names.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n =>
        {
            Assert.Equal(Brief.Anchor(n.Key), n.Value);
            Assert.StartsWith("### ", Docs.Read($"reference/needs#{n.Value}"), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void However_many_needs_and_however_long_their_entries_each_row_prints_exactly_its_needs_shapes()
    {
        // An app's modules adding needs, some naming Levee's, one a name Levee's takes, one its label written over lines.
        var levees = Brief.Needs(Brief.Shapes(Types));
        IReadOnlyList<Brief.Shape> Shapes(int length) =>
        [
            .. Brief.Shapes(Types).Select(s => s with { Text = s.Text + new string('.', length) }),
            .. Enumerable.Range(0, 150).Select(i => new Brief.Shape(
                i % 10 == 0 ? levees[i % levees.Count].Key : $"An app's need {i:000}",
                $"IOwn{i}", $"Its shape {i}.{new string('.', length)}", i % 2 == 0 ? "docs/own.md#Its heading" : "LEVEE021", $"`IOwn{i}`", $"Acme.Module{i % 3}")),
            new("A live screen?", "IAsked", "Asked.", "docs/own.md", "`IAsked`", "Acme.Module0"),
            new("a-live-screen", "ILiteral", "Literal.", "docs/own.md", "`ILiteral`\nover lines", "Acme.Module0"),
        ];
        var shapes = Shapes(0);
        var brief = Brief.Render(shapes, fetch: "dotnet levee brief 'Ada'\\''s Host' --no-build");

        Assert.Equal(brief, Brief.Render(Shapes(100_000), fetch: "dotnet levee brief 'Ada'\\''s Host' --no-build"));
        var rows = Rows(brief);
        var needs = Brief.Needs(shapes);
        Assert.Equal(needs.Count, rows.Length);
        Assert.InRange(Array.IndexOf(brief.Split('\n'), rows[^1]), 200, int.MaxValue);
        Assert.Contains("A need's entry: `dotnet levee brief 'Ada'\\''s Host' --no-build --need <name>`, its name as its row begins.", brief, StringComparison.Ordinal);
        Assert.Contains("- a-live-screen-2 → `ILiteral` over lines", rows);
        Assert.Contains("- a-live-screen-1 → `IAsked`", rows);
        foreach (var row in rows)
        {
            Assert.StartsWith("- ", row, StringComparison.Ordinal);
            var entry = Brief.Entries(shapes, [NameIn(row)]).Split('\n');
            var heading = Assert.Single(entry, l => l.StartsWith("## ", StringComparison.Ordinal))[3..];
            var need = Assert.Single(needs, n => n.Key == heading);
            Assert.Equal($"- {NameIn(row)} → {string.Join("; ", Brief.Index(need)).Replace("\n", " ", StringComparison.Ordinal)}", row);
            Assert.Equal(
                need.OrderBy(s => s.Type, StringComparer.Ordinal).Select(s =>
                    $"- `{s.Type}`{(s.From is null ? "" : $" ({s.From})")}: {s.Text} ({(s.From is not null && !Brief.IsRule(s.Doc) ? $"`{s.Doc}`" : Brief.Where(s.Doc))})"),
                entry.Where(l => l.StartsWith("- ", StringComparison.Ordinal)));
        }
        // Each shared need is one entry, Levee's shapes and the app's in it.
        Assert.Contains("\n- `IOwn0` (Acme.Module0): ", Brief.Entries(shapes, [Brief.Anchor(levees[0].Key)]), StringComparison.Ordinal);
        // A name is read before a need's text, so the app's need written `a-live-screen` is fetched by its own name.
        Assert.Contains("\n- `ILiteral` (Acme.Module0): ", Brief.Entries(shapes, ["a-live-screen-2"]), StringComparison.Ordinal);
        Assert.DoesNotContain("ILiteral", Brief.Entries(shapes, ["a-live-screen"]), StringComparison.Ordinal);
        Assert.Contains("\n- `IAsked` (Acme.Module0): ", Brief.Entries(shapes, ["A live screen?"]), StringComparison.Ordinal);
    }

    [Fact]
    public void Needs_asked_together_print_in_the_order_asked_each_once()
    {
        var shapes = Brief.Shapes(Types);

        var entries = Brief.Entries(shapes, ["work-after-a-commit-an-email-a-vendor-call-an-integration-event", "a-live-screen", "Work after a commit (an email, a vendor call, an integration event)"]);

        Assert.Equal(["## Work after a commit (an email, a vendor call, an integration event)", "## A live screen"], entries.Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)));
        Assert.StartsWith($"# Levee {Levee.Cli.Cli.Version}: the needs' entries\n", entries, StringComparison.Ordinal);
    }

    [Fact]
    public void A_need_not_found_names_those_its_name_is_in_the_command_listing_every_need_and_what_wasnt_read()
    {
        var shapes = Brief.Shapes(Types);

        var message = Assert.Throws<CliException>(() => Brief.Entries(shapes, ["live"], ["Host/Host.csproj didn't build."], "dotnet levee brief Host --no-build")).Message;

        Assert.StartsWith("No need is named live. Those whose name holds it: ", message, StringComparison.Ordinal);
        Assert.Contains("a-live-screen", message, StringComparison.Ordinal);
        Assert.Contains("Fix: dotnet levee brief Host --no-build lists every need", message, StringComparison.Ordinal);
        Assert.EndsWith("\nHost/Host.csproj didn't build.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_index_is_each_needs_labels_in_its_entrys_order_and_a_label_defaults_to_the_type()
    {
        Brief.Shape Shape(string type, string? index = null) => new("A need", type, "A shape.", "LEVEE001", index ?? $"`{type}`");

        Assert.Equal(["`IA`", "writes `IB`"], Brief.Index([Shape("IB", "writes `IB`"), Shape("IA")]));
    }

    [Fact]
    public void An_apps_shape_names_its_project_and_points_to_its_own_file_or_a_rule_never_to_Levees_docs()
    {
        var entry = Brief.Entries([
            new("A need", "IOurs", "Ours.", "docs/ours.md#Our heading", "`IOurs`", From: "Acme.Billing.Contracts"),
            new("A need", "IRuled", "Ruled.", "LEVEE021", "`IRuled`", From: "Acme.Billing.Contracts"),
            new("A need", "ILevees", "Levee's.", "docs/jobs.md#Scheduled work", "`ILevees`"),
        ], ["a-need"]);

        Assert.Contains("- `IOurs` (Acme.Billing.Contracts): Ours. (`docs/ours.md#Our heading`)\n", entry, StringComparison.Ordinal);
        Assert.Contains("- `IRuled` (Acme.Billing.Contracts): Ruled. (`dotnet levee explain LEVEE021`)\n", entry, StringComparison.Ordinal);
        Assert.Contains("- `ILevees`: Levee's. (`dotnet levee docs jobs#scheduled-work`)\n", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void An_identifier_with_a_fixed_format_is_briefed_as_a_value_object_with_its_pattern()
    {
        // In each alpha.5 trial an identifier with a fixed format was a bare string checked in a handler: the need
        // named an email, a postcode and a typed id, none of which reads as one.
        var shape = Assert.Single(Brief.Shapes(Types), s => s.Type == "[ValueObject]");

        Assert.Contains("a code or identifier with a fixed format: a serial number, a registration", shape.Need, StringComparison.Ordinal);
        Assert.Contains("[ValueObject(typeof(string), Pattern = ", shape.Text, StringComparison.Ordinal);
        Assert.Contains("Pattern = ...", shape.Index, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signed_in_credentials_record_is_briefed_with_its_access_words_as_LEVEE044_takes_it()
    {
        var shape = Assert.Single(Brief.Shapes(Types), s => s.Type == "[SignedIn]");

        Assert.Contains("a credential's kind adds IReadOnlySet<string> Access, its words, and IAccessLimitedPrincipal: Caller.Platform, "
            + "Caller.Client IScopedPrincipal adding string ScopeKey, Caller.ParentClient IParentScopedPrincipal adding string ParentKey", shape.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyed_vendor_send_is_briefed_as_keyed_by_a_send_id_the_job_carries()
    {
        // Both alpha.5 trials keyed a send by the id of what it was about, so a second send about it was answered as
        // the first; a version the caller read is shared by two sends one edit decides.
        var shape = Assert.Single(Brief.Shapes(Types), s => s.Type == "[ProviderAction]" && s.Text.Contains("Acts.ByKey)], keyed by a send id", StringComparison.Ordinal));

        Assert.StartsWith("[ProviderAction(\"name\", Acts.ByKey)], keyed by a send id it takes as a [SendId] parameter: WithIdempotencyKey(sendId).", shape.Text, StringComparison.Ordinal);
        Assert.Contains("names each distinct send the app means", shape.Text, StringComparison.Ordinal);
        Assert.Contains("give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message) and copied into the input of the job that sends by the operation that decides to send, so every rerun of one send repeats it", shape.Text, StringComparison.Ordinal);
        // A fresh id is made again wherever the deciding operation runs again, so it's held to a key: a caller's, or a process's step's.
        Assert.Contains("context.NewId() only in an operation that runs once, held by an idempotency key (its caller's, or the one a process's step sends it under)", shape.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("step run again", shape.Text, StringComparison.Ordinal);
        Assert.Contains(OncePerEntity, shape.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("version", shape.Text, StringComparison.Ordinal);
        Assert.Equal("docs/providers.md#What a key names", shape.Doc);
        var page = File.ReadAllText(Path.Combine(Repo, "docs", "providers.md"));
        var start = page.IndexOf("\n### What a key names\n", StringComparison.Ordinal);
        var section = page[start..page.IndexOf("\n### ", start + 1, StringComparison.Ordinal)];
        // The enqueue, what it copies into the job's input, and the send keyed on it.
        Assert.Contains("jobs.EnqueueAsync(new ChargeSubscription(subscription.Id, period.Amount, SendId: $\"{subscription.Id}:{period.Id}\"), null, ct)", section, StringComparison.Ordinal);
        Assert.Contains("`context.NewId()` is a send id only in an operation that runs once, held by its caller's idempotency key", section, StringComparison.Ordinal);
        Assert.Contains(".WithIdempotencyKey(sendId)", section, StringComparison.Ordinal);
        Assert.DoesNotContain("reopen", section, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_keyed_vendor_sends_index_line_names_the_send_id_not_the_thing_its_about()
    {
        // The third alpha.5 trials read the index alone and keyed by the entity: "once per thing it's for" reads as
        // one key per entity, and nothing on the line said where the send id comes from.
        var shape = Assert.Single(Brief.Shapes(Types), s => s.Type == "[ProviderAction]" && s.Text.Contains("Acts.ByKey)], keyed by a send id", StringComparison.Ordinal));

        Assert.DoesNotContain("once per thing", shape.Need, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("once per send", shape.Need, StringComparison.Ordinal);
        Assert.Contains("`WithIdempotencyKey(sendId)`", shape.Index, StringComparison.Ordinal);
        Assert.Contains("each intended send its own stable key in the job's input (the subscription and its billing period, the event's id)", shape.Index, StringComparison.Ordinal);
        Assert.Contains(OncePerEntity, shape.Index, StringComparison.Ordinal);
    }

    // An entity's id alone keys an action meant once per entity, ever, and nothing else: every surface says it this way.
    const string OncePerEntity = "the entity's id alone only for an action meant once per entity, ever";

    [Fact]
    public void The_provider_page_states_what_a_key_names_where_it_first_shows_a_keyed_action()
    {
        // The same trial read the page through head -142, and the section starts past it.
        var head = File.ReadAllLines(Path.Combine(Repo, "docs", "providers.md")).Take(120).ToArray();
        var first = Array.FindIndex(head, l => l.Contains("Acts.ByKey", StringComparison.Ordinal));
        Assert.NotEqual(-1, first);
        var end = Array.FindIndex(head, first, string.IsNullOrWhiteSpace);
        Assert.NotEqual(-1, end);
        var rule = string.Join(" ", head[first..end]);

        // Each intended send its own key, the same on every rerun of it: a key of the entity across its sends reads wrong here.
        Assert.Contains("give each intended send its own stable key, made of what durably names it (the subscription and its billing period, the id of the event that calls for a message)", rule, StringComparison.Ordinal);
        Assert.Contains("so every rerun of one send repeats it and the next send gets its own", rule, StringComparison.Ordinal);
        Assert.Contains(OncePerEntity, rule, StringComparison.Ordinal);
        Assert.Contains("[what a key names](#what-a-key-names)", rule, StringComparison.Ordinal);
        var rules = File.ReadAllText(Path.Combine(Repo, "docs", "rules.md")).ReplaceLineEndings(" ");
        Assert.Contains("give each intended send its own stable key, made of what durably names it (the subscription and its billing period", rules, StringComparison.Ordinal);
        Assert.Contains(OncePerEntity, rules, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_across_rows_or_work_split_across_workers_is_briefed_as_an_aggregate_and_jobs_not_a_row_lock()
    {
        // Every alpha.5 trial agent hand-wrote FromSql(... for update): a lock on a parent row to hold a rule across its
        // children's rows, and a batch claimed by a worker. Each has a shape that takes no lock.
        const string Need = "A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer";
        var shapes = Brief.Shapes(Types).Where(s => s.Need == Need).OrderBy(s => s.Type, StringComparer.Ordinal).ToList();

        Assert.Equal(["IAggregateRoot", "IJobs"], shapes.Select(s => s.Type));
        Assert.All(shapes, s => Assert.Equal("docs/aggregates.md#A rule across rows, without a row lock", s.Doc));
        Assert.Equal(
            "the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves; one job per item through `IJobs.EnqueueAsync(..., new JobOptions(Unique: true))`, its handler checking what's persisted, not a row lock",
            string.Join("; ", Brief.Index(shapes)));
        Assert.Contains("child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team)", shapes[0].Text, StringComparison.Ordinal);
        Assert.Contains("one is refused as store.stale", shapes[0].Text, StringComparison.Ordinal);
        Assert.Contains("with each row an aggregate of its own, two changes to two rows both commit", shapes[0].Text, StringComparison.Ordinal);
        Assert.Contains("if (!enqueued.IsSuccess) return enqueued.Error;", shapes[1].Text, StringComparison.Ordinal);
        Assert.Contains("Unique skips only a job equal to one still to run, so the job's handler checks what's persisted", shapes[1].Text, StringComparison.Ordinal);

        var page = File.ReadAllText(Path.Combine(Repo, "docs", "aggregates.md"));
        var start = page.IndexOf("\n## A rule across rows, without a row lock\n", StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        var section = page[start..page.IndexOf("\n## ", start + 1, StringComparison.Ordinal)];
        // The wrong shape, the rule on the root over its child rows, the run that checks each enqueue, the guard Unique
        // doesn't replace; and, the app's choice, when a lock is still the answer: never a counter, which Postgres already serializes.
        Assert.Contains("// Wrong: the rule lives between aggregates, held by a lock on a row neither operation changes", section, StringComparison.Ordinal);
        Assert.Contains("for update\", ct);", section, StringComparison.Ordinal);
        Assert.Contains("`Team.Remove` and `Team.StepDown`", Regex.Replace(section, @"\s+", " "), StringComparison.Ordinal);
        Assert.Contains("if (!enqueued.IsSuccess)\n            {\n                return enqueued.Error;", section, StringComparison.Ordinal);
        Assert.Contains("if (bill.IssuedAt is not null)\n        {\n            return Unit.Value;", section, StringComparison.Ordinal);
        Assert.Contains("What stops a bill being issued twice is the state the job checks", Regex.Replace(section, @"\s+", " "), StringComparison.Ordinal);
        var choice = page[page.IndexOf("\n## Your choice\n", StringComparison.Ordinal)..];
        Assert.Contains("**When a lock is still right.** Rarely", choice, StringComparison.Ordinal);
        Assert.Contains("Not a counter", choice, StringComparison.Ordinal);
        // The wrong shape and the jobs are compiled snippets (AggregatesPageTests holds them to the code the tests run).
        Assert.Contains("<!-- snippet: rule-across-rows-wrong -->", section, StringComparison.Ordinal);
        Assert.Contains("<!-- snippet: bills-run -->", section, StringComparison.Ordinal);
        // A raw read of a root selects xmin, and no page's example of one takes a lock.
        foreach (var doc in Directory.GetFiles(Path.Combine(Repo, "docs"), "*.md"))
        {
            Assert.All(File.ReadLines(doc).Where(l => l.Contains(".xmin from ", StringComparison.Ordinal)),
                l => Assert.DoesNotContain("for update", l, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Guidance_an_app_reads_names_none_of_the_trial_specs_own_words()
    {
        // Guidance tuned to the trial's spec would pass the trial and teach no other app: its examples are their own.
        var words = new Regex(@"partshub|work[ _]?orders?|\bshops?\b|\bmechanics?\b|\bvins?\b|repair shop|/status/|MapStatusPage|\bastra\b", RegexOptions.IgnoreCase);
        // The tests too: they're as public as the docs, and an example in one is copied as readily.
        var shipped = new[] { Path.Combine(Repo, "README.md"), Path.Combine(Repo, "CHANGELOG.md") }
            // A change's notes, before a release merges them into the changelog.
            .Concat(Directory.GetFiles(Path.Combine(Repo, ".keybump"), "*.md"))
            .Concat(Directory.GetFiles(Path.Combine(Repo, "tests"), "*.cs", SearchOption.AllDirectories))
            // The decisions too: each names where it came from neutrally (a trial), never the trial's scenario.
            .Concat(Directory.GetFiles(Path.Combine(Repo, "docs"), "*.md", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(Path.Combine(Repo, "src"), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)));

        Assert.Empty(shipped.Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                // A web's packages, installed under the docs' example web, are no one's guidance.
                && !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, n) => (f, n, line)))
            // This test's own pattern names them.
            .Where(l => words.IsMatch(l.line) && !l.line.Contains("new Regex(", StringComparison.Ordinal)).Select(l => $"{Path.GetRelativePath(Repo, l.f)}:{l.n + 1}: {l.line.Trim()}"));
    }

    [Theory]
    [InlineData("docs/operations.md#An operation", "operations#an-operation")]
    [InlineData("docs/jobs.md#Long-running work", "jobs#long-running-work")]
    [InlineData("docs/providers.md#Coming from SafeToRepeat or Repeats", "providers#coming-from-safetorepeat-or-repeats")]
    [InlineData("docs/clients.md#What it can't see", "clients#what-it-cant-see")]
    [InlineData("docs/subscriptions.md", "subscriptions")]
    [InlineData("docs/reference/needs.md", "reference/needs")]
    public void A_doc_is_read_with_the_docs_command(string doc, string target)
    {
        Assert.Equal($"`dotnet levee docs {target}`", Brief.Where(doc));
    }

    [Fact]
    public void A_rules_doc_is_read_with_explain()
    {
        Assert.Equal("`dotnet levee explain LEVEE021`", Brief.Where("LEVEE021"));
    }

    [Fact]
    public void A_type_a_package_records_removing_is_no_longer_declared()
    {
        var declared = Declared([
            ("Levee.IKept\nLevee.IGone\nLevee.IKept.Run() -> void", "*REMOVED*Levee.IGone\nLevee.INew"),
            ("Levee.Other.IGone", ""),
        ]);

        Assert.Equal(["Levee.IKept", "Levee.INew", "Levee.Other.IGone"], declared.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_brief_reads_the_packages_this_build_made()
    {
        // The test runs against the same build of Levee it ships in brief/, wherever that build's output went.
        var shipped = Path.Combine(AppContext.BaseDirectory, "brief", "Levee.dll");

        Assert.Equal(File.ReadAllBytes(typeof(Levee.IOperation).Assembly.Location), File.ReadAllBytes(shipped));
    }

    /// <summary>The packed tool briefs from every library Levee packs, read here from the csprojs rather than from the build that chose them.</summary>
    [Fact]
    public async Task The_packed_tool_carries_every_library_package_and_nothing_else()
    {
        var (feed, version) = await LeveePackages.PackedAsync(TimeSpan.FromMinutes(4), TestContext.Current.CancellationToken);
        var libraries = Directory.GetDirectories(Path.Combine(Repo, "src"))
            .Select(d => Path.Combine(d, Path.GetFileName(d) + ".csproj"))
            .Where(File.Exists)
            .Select(p => (Name: Path.GetFileNameWithoutExtension(p), Text: File.ReadAllText(p)))
            .Where(p => p.Text.Contains("<IsPackable>true</IsPackable>", StringComparison.Ordinal) && !p.Text.Contains("<PackAsTool>true</PackAsTool>", StringComparison.Ordinal))
            .Select(p => p.Name + ".dll");

        using var tool = System.IO.Compression.ZipFile.OpenRead(Path.Combine(feed, $"Levee.Cli.{version}.nupkg"));
        var briefed = tool.Entries.Where(e => Regex.IsMatch(e.FullName, "^tools/[^/]+/any/brief/[^/]+\\.dll$")).Select(e => e.Name);

        Assert.Equal(libraries.Order(StringComparer.Ordinal), briefed.Order(StringComparer.Ordinal));
    }

    /// <summary>Every package's public types: its Shipped and Unshipped type lines, less what its Unshipped records removing.</summary>
    private static List<string> Declared() =>
        Declared(Directory.GetFiles(Path.Combine(Repo, "src"), "PublicAPI.Shipped.txt", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (File.ReadAllText(f), File.ReadAllText(Path.Combine(Path.GetDirectoryName(f)!, "PublicAPI.Unshipped.txt")))));

    private static List<string> Declared(IEnumerable<(string Shipped, string Unshipped)> packages)
    {
        static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.Contains("->", StringComparison.Ordinal));
        const string Removed = "*REMOVED*";
        return [.. packages.SelectMany(p =>
        {
            var removed = Lines(p.Unshipped).Where(l => l.StartsWith(Removed, StringComparison.Ordinal)).Select(l => l[Removed.Length..]).ToHashSet(StringComparer.Ordinal);
            return Lines(p.Shipped).Concat(Lines(p.Unshipped).Where(l => !l.StartsWith(Removed, StringComparison.Ordinal))).Where(l => !removed.Contains(l));
        }).Distinct(StringComparer.Ordinal)];
    }

    private static List<string> Uncovered(IEnumerable<string> declared, IReadOnlyList<Brief.PublicType> types,
        IReadOnlyDictionary<string, string> partOf, IReadOnlyDictionary<string, string> unbriefed)
    {
        var problems = new List<string>();
        var byName = types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in declared)
        {
            if (!byName.TryGetValue(name, out var type))
            {
                problems.Add($"{name} is in a PublicAPI file but in no package the tool ships (src/Levee.Cli's LeveeBriefed), so no brief can name it.");
                continue;
            }
            if (!type.IsInterface && !type.IsAttribute)
            {
                continue;
            }
            shapes.Add(name);
            var briefed = type.Briefs.Count > 0;
            if (type.Briefs.Any(b => string.IsNullOrWhiteSpace(b.Need) || string.IsNullOrWhiteSpace(b.Text) || string.IsNullOrWhiteSpace(b.Doc)))
            {
                problems.Add($"{name} has a [Brief] with no need, shape or doc: say each, in words an agent can act on.");
            }
            else if (briefed && (partOf.ContainsKey(name) || unbriefed.ContainsKey(name)))
            {
                problems.Add($"{name} has a [Brief] and a reason it has none: drop the reason.");
            }
            else if (partOf.TryGetValue(name, out var owner))
            {
                var mention = type.IsAttribute ? type.Display.TrimEnd(']') : type.Display.Split('<')[0];
                var named = new Regex($@"(?<![\w.]){Regex.Escape(mention)}(?!\w)");
                if (!byName.TryGetValue(owner, out var of) || !of.Briefs.Any(b => named.IsMatch(b.Text)))
                {
                    problems.Add($"{name} is part of {owner}'s shape, which doesn't name it ({mention}): name it there, or brief it.");
                }
            }
            else if (!briefed && string.IsNullOrWhiteSpace(unbriefed.GetValueOrDefault(name)))
            {
                problems.Add($"{name} has no [Brief]: put [Brief(need, Shape = ..., Doc = ...)] on it, or give the reason it has none in BriefTests.");
            }
        }
        problems.AddRange(partOf.Keys.Concat(unbriefed.Keys).Where(n => !shapes.Contains(n))
            .Select(n => $"{n} is exempted but isn't a public interface or attribute of Levee's: drop it."));
        return problems;
    }

    private static List<string> MissingDocs(IEnumerable<Brief.Shape> shapes)
    {
        var rules = Explain.Rules();
        var problems = new List<string>();
        foreach (var shape in shapes)
        {
            var at = $"{shape.Type}'s brief ({shape.Need}): ";
            if (Brief.IsRule(shape.Doc))
            {
                if (!rules.ContainsKey(shape.Doc))
                {
                    problems.Add($"{at}{shape.Doc} is no rule docs/rules.md explains.");
                }
                continue;
            }
            var where = Brief.Where(shape.Doc);
            var target = where.Trim('`')["dotnet levee docs ".Length..];
            var hash = target.IndexOf('#', StringComparison.Ordinal);
            var page = Docs.Pages.FirstOrDefault(p => p.Slug == (hash < 0 ? target : target[..hash]));
            if (page is null)
            {
                problems.Add($"{at}{where} is no page the tool ships (one docs/sidebar.json lists outside its decisions; a rule by its id).");
            }
            else if (hash >= 0 && Docs.Headings(page.Markdown).Count(h => Brief.Anchor(h.Text) == target[(hash + 1)..]) != 1)
            {
                problems.Add($"{at}{where}: {page.Slug} has no heading there, or more than one.");
            }
        }
        return problems;
    }

    internal static string Repo { get; } = FindRepo();

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
