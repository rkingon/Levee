namespace Levee.Cli.Tests;

/// <summary>
/// Two models compared as a reviewer reads them: what was added, removed or changed, only the facts that changed, an unknown
/// said as unknown with its reason, and every name written as it is, never read as markdown.
/// </summary>
public sealed class ArchDiffTests
{
    private static readonly ArchModel Base = DiagramTests.Model();

    private static string Diff(ArchModel head) => ArchDiff.Markdown(Base, head, "main", "the working tree");

    private static OperationNode Operation => Base.Operations[0];

    private static TableNode Notes => Base.Tables[0];

    [Fact]
    public void The_same_model_is_no_structural_change()
    {
        Assert.Equal("""
            <!-- levee:diagram-diff -->
            ### Architecture: `App.Host`

            `main` → `the working tree`

            No structural change.

            """.ReplaceLineEndings("\n"), Diff(DiagramTests.Model()));
    }

    [Fact]
    public void Models_read_back_from_their_json_are_the_same_model()
    {
        // Each read builds its own lists: compared by reference, every known list would look changed.
        var json = ArchModelJson.Serialize(Base);

        Assert.EndsWith("No structural change.\n", ArchDiff.Markdown(ArchModelJson.Parse(json, "a"), ArchModelJson.Parse(json, "b"), "a", "b"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_operation_added_is_listed_whole_one_removed_by_name_and_one_changed_by_what_changed()
    {
        var added = Operation with { Name = "notes.archive", Access = "staff", Errors = ["notes.gone"] };
        var changed = Operation with { Access = "staff", Errors = ["notes.too_long"], Versioned = true };

        var diff = Diff(Base with { Operations = [added, changed] });

        Assert.Contains("1 added, 0 removed, 1 changed.", diff, StringComparison.Ordinal);
        Assert.Contains("\n#### Operations\n\n- added `notes.archive` in `App.Contracts`: `staff` · `read|write` · idempotency `idempotent` · scope `input` · errors `notes.gone`"
            + " · policy unknown[^1] · enqueues unknown[^2] · writes unknown[^3]\n", diff, StringComparison.Ordinal);
        Assert.Contains("- changed `notes.create` in `App.Contracts`: access `member` → `staff`; now versioned; errors +`notes.too_long`\n", diff, StringComparison.Ordinal);

        var removed = Diff(Base with { Operations = [] });

        Assert.Contains("- removed `notes.create` in `App.Contracts`\n", removed, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_is_written_unknown_and_its_reason_once_as_a_footnote()
    {
        var head = Base with { Tables = [Notes with { Isolation = Evidence.Unknown<IsolationView>("raw SQL in 003_Fix") }, Base.Tables[1]] };

        var diff = Diff(head);

        Assert.Contains("- changed `notes` (`App.AppDb`, migrations in `App.Adapters`): isolation `scope(Tenant)` → unknown[^1] (as of `001_Notes`)\n",
            diff, StringComparison.Ordinal);
        Assert.EndsWith("\n[^1]: Unknown: raw SQL in 003\\_Fix.\n", diff, StringComparison.Ordinal);
    }

    [Fact]
    public void A_contexts_tables_no_longer_proved_are_said_so_not_read_as_dropped()
    {
        // App.AppDb's list is no longer proved: its tables leave the model as an unknown count, never as removed tables alone.
        var head = Base with
        {
            Tables = [],
            Inventories = [Base.Inventories[0] with { Tables = Evidence.Unknown<int>("004_Copy keeps its MigrationBuilder in a local") }, Base.Inventories[1]],
        };

        var diff = Diff(head);
        var reversed = ArchDiff.Markdown(head, Base, "a", "b");

        Assert.Contains("- changed context `App.AppDb` (migrations in `App.Adapters`): tables 2 → unknown[^1]\n", diff, StringComparison.Ordinal);
        Assert.Contains("- changed context `App.AppDb` (migrations in `App.Adapters`): tables unknown[^1] → 2\n", reversed, StringComparison.Ordinal);
        // Neither way is a table it left out read as removed or added, nor counted.
        Assert.DoesNotContain("removed `notes`", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("added `notes`", reversed, StringComparison.Ordinal);
        Assert.Contains(": 0 added, 0 removed, 1 changed.", diff, StringComparison.Ordinal);
        Assert.Contains(": 0 added, 0 removed, 1 changed.", reversed, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fact_proved_after_being_unknown_is_a_change_both_ways()
    {
        var proved = Base with { Operations = [Operation with { Policy = Evidence.Of<IReadOnlyList<string>>(["member"], Evidence.Runtime) }] };

        Assert.Contains("policy unknown[^1] → `member`", Diff(proved), StringComparison.Ordinal);
        Assert.Contains("policy `member` → unknown[^1]", ArchDiff.Markdown(proved, Base, "a", "b"), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_unknowns_are_no_change_whatever_each_says_why_and_a_known_fact_is_compared_by_its_value_alone()
    {
        var head = Base with
        {
            Operations = [Operation with { Policy = Evidence.Unknown<IReadOnlyList<string>>("another reason") }],
            Tables = [Notes with { Isolation = Evidence.Of(Notes.Isolation.Value!, "EnableScopeIsolation in 004_Again"), Migration = "004_Again" }, Base.Tables[1]],
            Modules = [Base.Modules[0] with { Source = "said another way" }],
        };

        Assert.EndsWith("No structural change.\n", Diff(head), StringComparison.Ordinal);
    }

    [Fact]
    public void Known_to_be_none_and_unknown_are_different_facts()
    {
        var head = Base with { Tables = [Notes with { Child = Evidence.Unknown<ChildView?>("raw SQL in 003_Fix") }, Base.Tables[1]] };

        Assert.Contains("child none → unknown[^1]", Diff(head), StringComparison.Ordinal);
    }

    [Fact]
    public void A_childs_root_key_and_column_are_each_shown_when_they_change()
    {
        var was = Base with { Tables = [Notes with { Child = Evidence.Of<ChildView?>(new("notebooks", "NotebookId", "Id", "Tenant"), "HoldChildToRoot in 002") }, Base.Tables[1]] };
        var @is = was with { Tables = [was.Tables[0] with { Child = Evidence.Of<ChildView?>(new("notebooks", "NotebookId", "Key", "Tenant"), "HoldChildToRoot in 005") }, Base.Tables[1]] };

        var diff = ArchDiff.Markdown(was, @is, "a", "b");

        Assert.Contains("child of `notebooks`, its `NotebookId` the root's `Id`, held by `Tenant` → of `notebooks`, its `NotebookId` the root's `Key`, held by `Tenant`",
            diff, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declared_isolation_that_changes_while_the_proved_one_stays_unknown_is_shown()
    {
        var head = Base with { Tables = [Notes, Base.Tables[1] with { Declared = new("scope", "Owner") }] };

        Assert.Contains("declared `scope(Tenant)` → `scope(Owner)`", Diff(head), StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendors_dev_choice_and_actions_are_compared()
    {
        var adapters = Base.Roles[0];
        var vendor = adapters.Vendors[0] with
        {
            Actions = [new("rates.find", "reads"), new("rates.quote", "once")],
            DevChoice = Evidence.Of(new DevChoice(DevUse.Real, "the sandbox has no rates"), "[Provider]"),
        };

        var diff = Diff(Base with { Roles = [adapters with { Vendors = [vendor] }, .. Base.Roles.Skip(1)] });

        Assert.Contains("- changed `acme` in `App.Adapters`: actions +`rates.quote` (`once`); in development `drop` → `real`, because the sandbox has no rates\n",
            diff, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_declarations_of_one_provider_in_one_assembly_are_each_compared()
    {
        var adapters = Base.Roles[0];
        var first = adapters.Vendors[0];
        var was = Base with { Roles = [adapters with { Vendors = [first, first] }, .. Base.Roles.Skip(1)] };
        var @is = Base with { Roles = [adapters with { Vendors = [first, first with { Actions = [.. first.Actions, new("rates.quote", "once")] }] }, .. Base.Roles.Skip(1)] };

        var diff = ArchDiff.Markdown(was, @is, "a", "b");

        Assert.Contains("- changed `acme` in `App.Adapters` (declaration 2 of 2): actions +`rates.quote` (`once`)\n", diff, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_declaration_added_or_removed_beside_one_leaves_the_first_compared_with_itself()
    {
        var adapters = Base.Roles[0];
        var one = Base;
        var two = Base with { Roles = [adapters with { Vendors = [adapters.Vendors[0], adapters.Vendors[0]] }, .. Base.Roles.Skip(1)] };

        var added = ArchDiff.Markdown(one, two, "a", "b");
        var removed = ArchDiff.Markdown(two, one, "a", "b");

        Assert.Contains(": 1 added, 0 removed, 0 changed.", added, StringComparison.Ordinal);
        Assert.Contains("- added `acme` in `App.Adapters`: actions `rates.find` (`reads`) · in development `drop` (declaration 2 of 2)\n", added, StringComparison.Ordinal);
        Assert.Contains(": 0 added, 1 removed, 0 changed.", removed, StringComparison.Ordinal);
        Assert.Contains("- removed `acme` in `App.Adapters` (declaration 2 of 2)\n", removed, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declaration_added_or_removed_ahead_of_another_of_its_provider_is_matched_to_none_but_itself()
    {
        var adapters = Base.Roles[0];
        var first = adapters.Vendors[0];
        var other = first with { Actions = [new("rates.quote", "once")] };
        var one = Base;
        var two = Base with { Roles = [adapters with { Vendors = [other, first] }, .. Base.Roles.Skip(1)] };

        var added = ArchDiff.Markdown(one, two, "a", "b");
        var removed = ArchDiff.Markdown(two, one, "a", "b");

        Assert.Contains(": 1 added, 0 removed, 0 changed.", added, StringComparison.Ordinal);
        Assert.Contains("- added `acme` in `App.Adapters`: actions `rates.quote` (`once`) · in development `drop` (declaration 1 of 2)\n", added, StringComparison.Ordinal);
        Assert.Contains(": 0 added, 1 removed, 0 changed.", removed, StringComparison.Ordinal);
        Assert.Contains("- removed `acme` in `App.Adapters` (declaration 1 of 2)\n", removed, StringComparison.Ordinal);
    }

    [Fact]
    public void References_modules_ports_and_clients_are_compared_by_their_members()
    {
        var head = Base with
        {
            Roles = [.. Base.Roles.Take(2), Base.Roles[2] with { References = ["App.Adapters"] }, Base.Roles[3]],
            Modules = [Base.Modules[0] with { Assemblies = [.. Base.Modules[0].Assemblies, "App.Contracts"] }],
            Ports = [Base.Ports[0] with { Adapters = [.. Base.Ports[0].Adapters, new("App.Adapters", "other", "singleton")] }],
            Clients = [Base.Clients[0] with { Contracts = [] }],
        };

        var diff = Diff(head);

        Assert.Contains("- changed `App.Host` (`Host`): references −`App.Application`\n", diff, StringComparison.Ordinal);
        Assert.Contains("- changed `App`: assemblies +`App.Contracts`\n", diff, StringComparison.Ordinal);
        Assert.Contains("- changed `App.IRates` in `App.Application`: adapters +`other` in `App.Adapters` (`singleton`)\n", diff, StringComparison.Ordinal);
        Assert.Contains("- changed `App.Site`: contracts −`App.Contracts`\n", diff, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_read_without_its_solution_is_said_even_where_nothing_else_changed()
    {
        var diff = Diff(Base with { Host = Base.Host with { Solution = null } });

        Assert.Contains("Only `main` was read with its solution", diff, StringComparison.Ordinal);
        Assert.EndsWith("No structural change.\n", diff, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain", "`plain`")]
    [InlineData("List`1", "``List`1``")]
    [InlineData("`edge`", "`` `edge` ``")]
    [InlineData("a|b <b>c</b>", "`a|b <b>c</b>`")]
    [InlineData("two\nlines", "`two lines`")]
    [InlineData("", "(empty)")]
    public void A_name_is_a_code_span_nothing_in_it_can_close(string name, string written) => Assert.Equal(written, ArchDiff.Code(name));

    [Fact]
    public void Prose_is_escaped_so_a_reason_cant_open_a_heading_a_footnote_or_html()
    {
        Assert.Equal("\\# x \\[^1\\]: \\<\\!-- levee:diagram-diff --\\> \\*y\\* \\& z", ArchDiff.Escape("# x\n[^1]: <!-- levee:diagram-diff --> *y* & z"));
    }

    [Fact]
    public void A_name_that_forges_the_marker_stays_inside_its_code_span()
    {
        var diff = Diff(Base with { Operations = [Operation with { Name = ArchDiff.Marker }] });

        Assert.StartsWith(ArchDiff.Marker + "\n", diff, StringComparison.Ordinal);
        Assert.Contains($"`{ArchDiff.Marker}`", diff, StringComparison.Ordinal);
        Assert.Single(diff.Split('\n'), l => l == ArchDiff.Marker);
    }

    [Fact]
    public void The_same_two_models_write_the_same_bytes()
    {
        var head = Base with { Operations = [], Tables = [], Ports = [] };

        Assert.Equal(Diff(head), Diff(head));
    }
}
