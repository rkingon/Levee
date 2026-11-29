using System.Text.RegularExpressions;
using Levee.Cases;

namespace Levee.Cli.Tests;

/// <summary>
/// docs/aggregates.md says what Levee does to an aggregate case by case, so the page is held to the tests that prove it:
/// the concurrency table to the answers the integration tests assert (<see cref="AggregateCases"/>), its code to the files
/// it quotes, and every other case to a test of that name.
/// </summary>
public sealed class AggregatesPageTests
{
    private static readonly string Source = File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", "aggregates.md"));

    /// <summary>The page as prose reads, however its lines wrap.</summary>
    private static readonly string Page = Regex.Replace(Source, @"\s+", " ");

    private static string Tests(string name) => File.ReadAllText(Path.Combine(BriefTests.Repo, "tests", "Levee.IntegrationTests", $"{name}.cs"));

    private const string Rows = "ChildRowTests";
    private const string Shapes = "ChildRowShapeTests";
    private const string Squads = "SquadTests";
    private const string Rules = "RuleAcrossRowsTests";
    private const string Roots = "ConcurrencyTests";

    /// <summary>The concurrency table's rows: Case, Answer, Why, Retry.</summary>
    private static List<string[]> Table()
    {
        var section = Source[Source.IndexOf("\n## Concurrency, case by case\n", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\n## ", 1, StringComparison.Ordinal)];
        return [.. section.Split('\n').Where(l => l.StartsWith("| ", StringComparison.Ordinal)).Skip(1)
            .Select(l => l.Trim().Trim('|').Split(" | ").Select(c => c.Trim()).ToArray())];
    }

    [Fact]
    public void The_concurrency_table_is_the_cases_the_integration_tests_assert()
    {
        var rows = Table();

        Assert.Equal(AggregateCases.All.Select(c => c.Situation), rows.Select(r => r[0]));
        foreach (var (c, row) in AggregateCases.All.Zip(rows))
        {
            Assert.Equal(4, row.Length);
            Assert.Equal(AggregateCases.AnswerCell(c), row[1]);
            Assert.Equal(AggregateCases.RetryCell(c), row[3]);
        }
    }

    [Fact]
    public void Every_case_is_answered_and_retried_by_an_integration_test()
    {
        // Each case's answer is asserted from the shared data, never from a literal a test could change alone.
        var sources = Directory.GetFiles(Path.Combine(BriefTests.Repo, "tests", "Levee.IntegrationTests"), "*.cs")
            .Where(f => !Path.GetFileName(f).StartsWith("AggregateCases", StringComparison.Ordinal))
            .Select(File.ReadAllText).ToList();

        // By the case's id, or, in a theory, by a variable named for what its data answers.
        bool Asserts(string source, string how, string id) =>
            source.Contains($"AggregateCases.{how}(\"{id}\"", StringComparison.Ordinal)
            || (source.Contains($"\"{id}\"", StringComparison.Ordinal) && source.Contains($"AggregateCases.{how}(answered,", StringComparison.Ordinal));
        foreach (var c in AggregateCases.All)
        {
            Assert.True(sources.Any(s => Asserts(s, "Answered", c.Id)), $"No integration test asserts what {c.Id} is answered.");
            Assert.True(c.Retry == AggregateCases.Retry.None || sources.Any(s => Asserts(s, "Retried", c.Id)), $"No integration test retries {c.Id}.");
        }
        // The tests over the team's cases name no answer of their own.
        Assert.DoesNotMatch(@"LeveeErrors\.(Stale|Contention)", Tests(Rows));
    }

    /// <summary>A code block introduced by the file it's from (<c>(`path`):</c>), its lines in that file in order; <c>// ...</c> elides.</summary>
    [Fact]
    public void Every_quoted_block_is_in_the_file_it_names()
    {
        var quoted = Regex.Matches(Source, @"\(`((?:tests|src)/[^`]+\.cs)`\):\n\n```\w+\n(.*?)\n```", RegexOptions.Singleline);

        Assert.True(quoted.Count >= 8, $"{quoted.Count} quoted blocks");
        foreach (Match block in quoted)
        {
            var file = File.ReadAllLines(Path.Combine(BriefTests.Repo, block.Groups[1].Value)).Select(l => l.Trim()).ToList();
            var at = 0;
            foreach (var line in block.Groups[2].Value.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l != "// ..."))
            {
                var found = file.FindIndex(at, l => l == line);
                Assert.True(found >= 0, $"{block.Groups[1].Value} has no \"{line}\" after line {at}.");
                at = found + 1;
            }
        }
    }

    public static TheoryData<string, string, string, string[]> Cases() => new()
    {
        // You write
        { "auto-includes each child collection", Rows, "A_team_loads_with_every_member", [] },
        { "leaves a child's `Guid` id the app's", Shapes, "A_child_is_keyed_by_one_column_of_any_type", [] },
        { "for the app's role and the owner alike", Rows, "A_member_of_another_scope_cant_sit_under_a_team_as_the_apps_role_or_the_owner", [] },
        { "a child table without that key (validated, over columns that can't be null), or held by other policies than its root's, is refused", Rows,
            "A_child_table_not_held_to_its_roots_scope_fails_before_the_first_operation", ["UnkeyedCrewsDb", "SharedCrewsDb", "NullableCrewsDb", "UnvalidatedCrewsDb"] },
        // What a save does
        { "A write a trigger drops", Squads, "A_root_write_a_trigger_drops_fails_the_save", [] },
        { "So a save writes each root it changes exactly once", Rows, "A_save_writes_its_teams_row_once_whether_or_not_the_team_changed_too", [] },
        { "A root holding no children runs none of this", Squads, "Two_roots_keyed_by_arrays_are_edited_in_one_save", [] },
        // A rule across rows, without a row lock
        { "both step-downs commit (`Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them`)", Rules,
            "Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them", [] },
        { "once it has one, it keeps one (`A_teams_last_lead_neither_steps_down_nor_is_removed`)", Rules, "A_teams_last_lead_neither_steps_down_nor_is_removed", [] },
        { "the rule refuses it (`A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once`)", Rules,
            "A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once", [] },
        { "persisted with the bill (`One_job_per_item_issues_each_once_however_often_the_run_runs`)", Rules, "One_job_per_item_issues_each_once_however_often_the_run_runs", [] },
        // History
        { "A member added, promoted, then removed (with another lead on the team), as the audit holds it", Rows, "A_members_change_is_its_teams_history_and_keeps_what_changed_on_the_member", [] },
        { "each column as Postgres renders it (`to_jsonb`: an enum's label, an interval's own fields, an array's nulls", Squads, "A_hands_history_is_each_column_as_Postgres_renders_it", [] },
        { "a `json` column as its text, which `jsonb` would refuse or rewrite", Squads, "A_json_columns_history_is_its_text_as_kept", [] },
        { "a generated key or a store default is there", Squads, "A_hands_history_is_what_the_store_holds", [] },
        { "a value the store rounds or a converter rewrites is what's kept", Squads, "A_hand_the_operation_wrote_and_changes_again_is_held_to_its_own_write", [] },
        { "so a marked column is in the record only when it changed", Squads, "A_secret_column_the_store_generates_is_in_a_hands_history_only_when_it_changed", [] },
        // What's refused, and why
        { "A grandchild: a child navigating to a row, or a row keyed to a child", Shapes, "A_child_row_is_mapped_in_one_shape", ["GrandchildDb", "GrandchildByKeyDb"] },
        { "Another aggregate holding a key to a child", Shapes, "A_child_row_is_mapped_in_one_shape", ["KeyedFromAnotherRootDb"] },
        { "A many-to-many link, from a root or a child", Shapes, "A_child_row_is_mapped_in_one_shape", ["ManyToManyDb", "ChildManyToManyDb"] },
        { "A child split across tables, sharing one, or read from a view, SQL or a function; a root likewise", Shapes, "A_child_row_is_mapped_in_one_shape",
            ["SplitChildDb", "ViewChildDb", "TableAndViewChildDb", "ViewedRootDb"] },
        { "A child or a root in an inheritance hierarchy", Shapes, "A_child_row_is_mapped_in_one_shape", ["InheritedChildDb"] },
        { "A child or a root in an inheritance hierarchy", Roots, "An_aggregate_is_mapped_in_the_shapes_its_version_covers", ["TptOrdersDb", "DerivedRootDb"] },
        { "An owned type (`OwnsMany`, `OwnsOne`), on a root or a child", Shapes, "A_child_row_is_mapped_in_one_shape", ["OwnedChildrenDb", "OwnedOnChildDb"] },
        { "Two collections of one child type on a root", Shapes, "A_child_row_is_mapped_in_one_shape", ["TwoCollectionsDb"] },
        { "One child type held by two roots", Shapes, "A_child_row_is_mapped_in_one_shape", ["TwoRootsDb"] },
        { "A single entity navigated to from a root", Shapes, "A_child_row_is_mapped_in_one_shape", ["SingleChildDb"] },
        { "A single entity navigated to from a root", Roots, "An_aggregate_is_mapped_in_the_shapes_its_version_covers", ["RootReferenceDb"] },
        { "A navigation from a child to anything but its root", Shapes, "A_child_row_is_mapped_in_one_shape", ["ChildNavigatesToRootDb"] },
        { "A child's own cascade or set-null key", Shapes, "A_child_row_is_mapped_in_one_shape", ["ChildCascadeDb", "ChildSetNullDb"] },
        { "An optional or restricted key to the root", Shapes, "A_child_row_is_mapped_in_one_shape", ["OptionalParentDb", "RestrictedParentDb"] },
        { "A child keyed by more than one column", Shapes, "A_child_row_is_mapped_in_one_shape", ["CompositeChildKeyDb"] },
        { "A root with children keyed by more than one column", Shapes, "A_child_row_is_mapped_in_one_shape", ["CompositeRootDb"] },
        { "keyed by anything but a `Guid`, `int`, `long`, text or a typed id over one", Shapes, "A_child_row_is_mapped_in_one_shape", ["TimedPagesDb"] },
        { "A root with children keyed by a column the audit can't name it by: text, or a `Guid` kept as text", Shapes, "A_child_row_is_mapped_in_one_shape", ["TextRootDb", "GuidAsTextRootDb"] },
        { "Auto-include turned off", Shapes, "A_child_row_is_mapped_in_one_shape", ["NotIncludedDb"] },
        { "A child's version mapped to a column of its own", Shapes, "A_child_row_is_mapped_in_one_shape", ["UnversionedChildDb"] },
        { "A JSON or optional complex type on a child, at any depth", Shapes, "A_child_row_is_mapped_in_one_shape", ["JsonItemsDb", "OptionalItemsDb", "NestedOptionalItemsDb"] },
        { "An entity deleted with a root (a cascade key) that the root doesn't hold, owned or not", Shapes, "A_child_row_is_mapped_in_one_shape", ["StrayChildDb", "OwnedStrayDb"] },
        { "A root's or a child's key marked `[Secret]` or `[Personal]`", Shapes, "A_child_row_is_mapped_in_one_shape", ["MarkedChildKeyDb", "MarkedRootKeyDb"] },
        { "A root with children and no column it may set to itself", Shapes, "A_child_row_is_mapped_in_one_shape", ["IdentityOnlyRootDb"] },
        { "A root without a version", Roots, "A_root_without_a_version_is_refused_at_start", [] },
        { "A save interceptor registered after Levee's", Rows, "A_save_interceptor_after_Levees_is_refused_at_start", [] },
        { "A child table without the key to its root's id and scope", Rows, "A_child_table_not_held_to_its_roots_scope_fails_before_the_first_operation", [] },
        // Bypasses
        { "`ExecuteUpdate` and `ExecuteDelete` of a child table", Rows, "A_set_based_write_of_a_child_table_is_refused_and_of_a_roots_table_moves_its_version",
            ["update-members", "delete-members", "update-through-projection", "set-team-from-member", "update-team-through-projection"] },
        { "`ExecuteUpdate` of a root's table", Rows, "A_set_based_write_of_a_child_table_is_refused_and_of_a_roots_table_moves_its_version", ["update-teams"] },
        { "A save another interceptor suppressed", Rows, "A_save_another_interceptor_suppressed_fails_the_operation", [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_on_the_page_is_a_test(string words, string tests, string test, string[] cases)
    {
        var source = Tests(tests);

        Assert.Contains(words, Page, StringComparison.Ordinal);
        Assert.Matches(new Regex($@"public (async Task|void) {test}\("), source);
        foreach (var name in cases)
        {
            Assert.Contains($"\"{name}\"", source.Replace($"nameof({name})", $"\"{name}\"", StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_refusal_in_the_shape_tests_is_on_the_page()
    {
        // A shape start refuses that the page doesn't list would be a refusal an app meets without its why.
        var refused = Regex.Matches(Tests(Shapes), @"\{ nameof\((\w+)\), """).Select(m => m.Groups[1].Value);
        var named = Cases().SelectMany(c => c.Data.Item4).ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain(refused, r => !named.Contains(r));
    }

    [Fact]
    public void The_page_is_a_guide_in_the_docs_anatomy()
    {
        var headings = Source.Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..]).ToList();

        Assert.Equal(
            ["Levee decides", "You write", "What a save does", "Concurrency, case by case", "A rule across rows, without a row lock", "History", "Cost",
                "Coming from elsewhere", "What holds it", "Your choice", "Not here"],
            headings);
        Assert.Contains("```mermaid sequenceDiagram", Page, StringComparison.Ordinal);
    }
}
