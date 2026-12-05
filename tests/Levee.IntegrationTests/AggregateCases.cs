namespace Levee.Cases;

/// <summary>
/// The concurrency cases docs/aggregates.md tabulates, each with what it's answered and whether a fresh call helps. The
/// integration test of each asserts both against the store, and the page's table is checked against them, so neither the
/// page nor a test changes an answer alone. Compiled into the integration tests and the CLI tests alike.
/// </summary>
internal static partial class AggregateCases
{
    public enum Answer
    {
        Succeeds,
        Stale,
        Contention,
        Internal,
    }

    public enum Retry
    {
        /// <summary>Nothing failed.</summary>
        None,

        /// <summary>A fresh call, which reads the aggregate again, succeeds.</summary>
        FreshCallSucceeds,

        /// <summary>The same call meets the same answer again.</summary>
        SameAnswer,

        /// <summary>Transient: a fresh call succeeds, and a client with an idempotency key, or a job, makes it.</summary>
        Automatic,
    }

    /// <param name="Situation">The case as the page's table names it, word for word.</param>
    /// <param name="Tests">The integration tests that assert it, each by its method's name.</param>
    public sealed record Case(string Id, string Situation, Answer Answer, Retry Retry, params string[] Tests);

    public static IReadOnlyList<Case> All { get; } =
    [
        new("different-members", "Two operations change different members of one team at once", Answer.Stale, Retry.FreshCallSucceeds,
            "Edits_of_two_members_of_one_team_at_once_commit_one_and_refuse_the_other_as_stale"),
        new("versioned", "A versioned edit of a member (`IVersionedOperation<TeamId>`) after the team moved", Answer.Stale, Retry.FreshCallSucceeds,
            "A_versioned_edit_of_a_member_is_held_to_its_teams_version"),
        new("read-moved", "A write held to the team it only read (`IReadVersionedOperation<TeamId>`), after the team moved", Answer.Stale, Retry.FreshCallSucceeds,
            "A_write_held_to_the_team_it_read_is_stale_when_the_team_moved_before_it_commits"),
        new("read-unwritable", "A write held to a root its scope reads but may not write (shared across scopes, a parent's rows)", Answer.Internal, Retry.SameAnswer,
            "A_tenants_write_held_to_a_root_it_may_only_read_fails_internal_saying_why"),
        new("removed-elsewhere", "A member another operation removed after this one read it", Answer.Stale, Retry.FreshCallSucceeds,
            "A_member_another_operation_removed_is_stale_and_a_fresh_call_succeeds"),
        new("changed-elsewhere", "A member another operation changed after this one read it on its own", Answer.Stale, Retry.FreshCallSucceeds,
            "A_member_read_before_another_operation_changed_it_is_stale_as_its_team_saves"),
        new("reloaded", "The team reloaded (`Entry(team).ReloadAsync()`) after another operation added a member, or its members read before it", Answer.Stale, Retry.FreshCallSucceeds,
            "Members_read_at_another_version_of_the_team_are_stale_and_a_fresh_call_succeeds"),
        new("partial-load", "A partial load: `Include(t => t.Members.Where(...))`, `Take`, `IgnoreAutoIncludes()` and a subset loaded by hand, or a team removed without its members", Answer.Internal, Retry.SameAnswer,
            "A_team_loaded_without_all_its_members_is_refused_as_it_saves"),
        new("two-teams-one-partial", "Two teams in one save, one loaded whole and one in part", Answer.Internal, Retry.SameAnswer,
            "Two_teams_in_one_save_one_loaded_in_part_is_internal_however_often_its_tried"),
        new("attached", "A disconnected attach: a member read apart and `Attach`ed or `Update`d, given a state by hand, or the team attached again after `ChangeTracker.Clear()`", Answer.Internal, Retry.SameAnswer,
            "A_team_loaded_without_all_its_members_is_refused_as_it_saves"),
        new("apart", "A member changed or added apart from its team (the team not tracked), or moved to another team", Answer.Internal, Retry.SameAnswer,
            "A_member_changed_apart_from_its_team_is_refused", "A_member_moved_to_another_team_is_refused_before_anything_is_written"),
        new("raw-before", "Raw SQL inserts or deletes a member and commits before the operation loads the team", Answer.Succeeds, Retry.None,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load"),
        new("raw-insert-during", "Raw SQL inserts a member, committing after the operation loads the team and before its save checks the members", Answer.Internal, Retry.FreshCallSucceeds,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load"),
        new("raw-delete-during", "Raw SQL deletes a member, committing after the operation loads the team and before its save checks the members", Answer.Stale, Retry.FreshCallSucceeds,
            "Raw_sql_on_a_child_table_is_loaded_when_it_commits_first_and_found_at_the_save_when_it_lands_during_a_load"),
        new("opposite-one-save", "One save changes two teams, another the same two in the opposite order", Answer.Stale, Retry.FreshCallSucceeds,
            "Two_saves_over_the_same_two_teams_in_opposite_orders_take_them_in_one_order"),
        new("opposite-flushes", "Two operations flush the same two teams in opposite orders, one team per flush", Answer.Contention, Retry.Automatic,
            "Two_operations_flushing_the_same_two_teams_in_opposite_orders_answer_one_contention_to_try_again"),
    ];

    public static Case Of(string id) => All.Single(c => c.Id == id);

    public static bool Transient(Answer answer) => answer == Answer.Contention;

    /// <summary>The page's Answer cell for a case.</summary>
    public static string AnswerCell(Case c) => c.Answer switch
    {
        Answer.Succeeds => "Succeeds",
        Answer.Stale => "`store.stale`, a 409, not transient",
        Answer.Contention => "`store.contention`, transient",
        _ => "`internal`, not transient",
    };

    /// <summary>The page's Retry cell for a case.</summary>
    public static string RetryCell(Case c) => c.Retry switch
    {
        Retry.None => "Nothing to retry",
        Retry.FreshCallSucceeds => "Yes: a fresh call reads it again and succeeds",
        Retry.SameAnswer => "No: the same call answers the same",
        _ => "Yes: it's transient, so a fresh call succeeds, and `LeveeClient` (a write with an idempotency key, within its budget) or a job (within its attempts) makes it",
    };
}
