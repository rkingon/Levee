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
    public sealed record Case(string Id, string Situation, Answer Answer, Retry Retry);

    public static IReadOnlyList<Case> All { get; } =
    [
        new("different-members", "Two operations change different members of one team at once", Answer.Stale, Retry.FreshCallSucceeds),
        new("versioned", "A versioned edit of a member (`IVersionedOperation<TeamId>`) after the team moved", Answer.Stale, Retry.FreshCallSucceeds),
        new("removed-elsewhere", "A member another operation removed after this one read it", Answer.Stale, Retry.FreshCallSucceeds),
        new("changed-elsewhere", "A member another operation changed after this one read it on its own", Answer.Stale, Retry.FreshCallSucceeds),
        new("reloaded", "The team reloaded (`Entry(team).ReloadAsync()`) after another operation added a member, or its members read before it", Answer.Stale, Retry.FreshCallSucceeds),
        new("partial-load", "A partial load: `Include(t => t.Members.Where(...))`, `Take`, `IgnoreAutoIncludes()` and a subset loaded by hand, or a team removed without its members", Answer.Internal, Retry.SameAnswer),
        new("two-teams-one-partial", "Two teams in one save, one loaded whole and one in part", Answer.Internal, Retry.SameAnswer),
        new("attached", "A disconnected attach: a member read apart and `Attach`ed or `Update`d, given a state by hand, or the team attached again after `ChangeTracker.Clear()`", Answer.Internal, Retry.SameAnswer),
        new("apart", "A member changed or added apart from its team (the team not tracked), or moved to another team", Answer.Internal, Retry.SameAnswer),
        new("raw-before", "Raw SQL inserts or deletes a member and commits before the operation loads the team", Answer.Succeeds, Retry.None),
        new("raw-insert-during", "Raw SQL inserts a member, committing after the operation loads the team and before it saves", Answer.Internal, Retry.FreshCallSucceeds),
        new("raw-delete-during", "Raw SQL deletes a member, committing after the operation loads the team and before it saves", Answer.Stale, Retry.FreshCallSucceeds),
        new("opposite-one-save", "One save changes two teams, another the same two in the opposite order", Answer.Stale, Retry.FreshCallSucceeds),
        new("opposite-flushes", "Two operations flush the same two teams in opposite orders, one team per flush", Answer.Contention, Retry.Automatic),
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
