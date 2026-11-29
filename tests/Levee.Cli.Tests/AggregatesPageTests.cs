using System.Text.RegularExpressions;

namespace Levee.Cli.Tests;

/// <summary>
/// docs/aggregates.md says what Levee does to an aggregate case by case, so each case is held to the integration test that
/// proves it: the page's words, and a test of that name (with its cases) in tests/Levee.IntegrationTests.
/// </summary>
public sealed class AggregatesPageTests
{
    private static readonly string Source = File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", "aggregates.md"));

    /// <summary>The page as prose reads, however its lines wrap.</summary>
    private static readonly string Page = Regex.Replace(Source, @"\s+", " ");

    private const string Rows = "ChildRowTests";
    private const string Shapes = "ChildRowShapeTests";
    private const string Squads = "SquadTests";
    private const string Rules = "RuleAcrossRowsTests";
    private const string Roots = "ConcurrencyTests";

    public static TheoryData<string, string, string, string[]> Cases() => new()
    {
        // The shape
        { "auto-includes each child collection, so a team never loads without its members", Rows, "A_team_loads_with_every_member", [] },
        { "leaves a child's `Guid` id the app's", Shapes, "A_child_is_keyed_by_one_column_of_any_type", [] },
        { "The key holds for the owner too, past row-level security", Rows, "A_member_of_another_scope_cant_sit_under_a_team_as_the_apps_role_or_the_owner", [] },
        { "a child table without that key (validated, over columns that can't be null), or held by other policies than its root's, is refused", Rows,
            "A_child_table_not_held_to_its_roots_scope_fails_before_the_first_operation", ["UnkeyedCrewsDb", "SharedCrewsDb", "NullableCrewsDb", "UnvalidatedCrewsDb"] },
        // What a save does
        { "A write a trigger drops", Squads, "A_root_write_a_trigger_drops_fails_the_save", [] },
        { "So a save writes each root it changes exactly once", Rows, "A_save_writes_its_teams_row_once_whether_or_not_the_team_changed_too", [] },
        { "A root holding no children runs none of this", Squads, "Two_roots_keyed_by_arrays_are_edited_in_one_save", [] },
        // Concurrency, case by case
        { "Two operations change different members of one team at once", Rows, "Edits_of_two_members_of_one_team_at_once_commit_one_and_refuse_the_other_as_stale", [] },
        { "A versioned edit of a member", Rows, "A_versioned_edit_of_a_member_is_held_to_its_teams_version", [] },
        { "A member another operation removed after this one read it", Rows, "A_member_another_operation_removed_is_stale_and_a_fresh_call_succeeds", [] },
        { "A member another operation changed after this one read it on its own", Rows, "A_member_read_before_another_operation_changed_it_is_stale_as_its_team_saves", ["read-then-remove", "read-then-add"] },
        { "The root reloaded (`Entry(team).ReloadAsync()`) after another operation added a member, or the members read before the team", Rows,
            "Members_read_at_another_version_of_the_team_are_stale_and_a_fresh_call_succeeds", ["reload-then-add", "members-then-team"] },
        { "A partial load: `Include(t => t.Members.Where(...))`, `Take`, `IgnoreAutoIncludes()` and a subset loaded by hand, or a root removed without its children", Rows,
            "A_team_loaded_without_all_its_members_is_refused_as_it_saves", ["filtered", "taken", "loaded-in-part", "remove-partial"] },
        { "A disconnected attach: a child read apart and `Attach`ed or `Update`d, given a state by hand, or the graph attached again after `ChangeTracker.Clear()`", Rows,
            "A_team_loaded_without_all_its_members_is_refused_as_it_saves", ["attached", "attached-all", "state-by-hand", "cleared"] },
        { "A child changed or added apart from its root (the root not tracked)", Rows, "A_member_changed_apart_from_its_team_is_refused", ["add-apart", "change-apart"] },
        { "or moved to another root | `internal`, nothing written", Rows, "A_member_moved_to_another_team_is_refused_before_anything_is_written", ["move-by-key", "move-by-collection"] },
        { "Raw SQL inserts or deletes a member, and commits before the operation loads the team | Succeeds", Rows,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load", ["insert", "delete"] },
        { "Raw SQL inserts a member while the operation holds the team | `internal`, not transient", Rows,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load", [] },
        { "Raw SQL deletes a member while the operation holds the team | `store.stale`", Rows,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load", [] },
        { "One save changes two teams, another the same two in the opposite order | One commits; the other is `store.stale`, no deadlock", Rows,
            "Two_saves_over_the_same_two_teams_in_opposite_orders_take_them_in_one_order", [] },
        { "Two operations flush the same two teams in opposite orders, one team per flush | One commits; the other is `store.contention`", Rows,
            "Two_operations_flushing_the_same_two_teams_in_opposite_orders_answer_one_contention_to_try_again", [] },
        // A rule across rows, without a row lock
        { "both step-downs commit (`Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them`)", Rules,
            "Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them", [] },
        { "the rule refuses it (`A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once`)", Rules,
            "A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once", [] },
        { "persisted with the bill (`One_job_per_item_issues_each_once_however_often_the_run_runs`)", Rules, "One_job_per_item_issues_each_once_however_often_the_run_runs", [] },
        // History
        { "A member added, promoted, then removed, as the audit holds it", Rows, "A_members_change_is_its_teams_history_and_keeps_what_changed_on_the_member", [] },
        { "each column as Postgres renders it (`to_jsonb`: an enum's label, an interval's own fields, an array's nulls", Squads, "A_hands_history_is_each_column_as_Postgres_renders_it", [] },
        { "a `json` column as its text, which `jsonb` would refuse or rewrite", Squads, "A_json_columns_history_is_its_text_as_kept", [] },
        { "a generated key or a store default is there", Squads, "A_hands_history_is_what_the_store_holds", [] },
        { "a value the store rounds or a converter rewrites is what's kept", Squads, "A_hand_the_operation_wrote_and_changes_again_is_held_to_its_own_write", [] },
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
        var source = File.ReadAllText(Path.Combine(BriefTests.Repo, "tests", "Levee.IntegrationTests", $"{tests}.cs"));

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
        var source = File.ReadAllText(Path.Combine(BriefTests.Repo, "tests", "Levee.IntegrationTests", $"{Shapes}.cs"));
        var refused = Regex.Matches(source, @"\{ nameof\((\w+)\), """).Select(m => m.Groups[1].Value);
        var named = Cases().Select(c => (string[])c.Data.Item4).SelectMany(c => c).ToHashSet(StringComparer.Ordinal);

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
