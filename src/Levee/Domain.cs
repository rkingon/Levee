namespace Levee;

/// <summary>An aggregate's root: the only thing a repository loads or saves, and changed only through its own methods (LEVEE007).</summary>
[Brief("State with rules of its own (an order, an account)",
    Shape = "An aggregate: its root an IAggregateRoot in Domain, changed only by its methods, loaded whole, saved through an IRepository<TAggregate> port its adapter implements; a part needing a table (a unique index, its own key), a child row in one collection of the root (HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired()), in the root's scope; an unconstrained value, a complex type on the root's row.",
    Index = "an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port",
    Doc = "docs/aggregates.md#You write")]
[Brief("A rule across rows concurrent changes mustn't break (a team keeps a lead), or work split across workers: where a row lock looks like the answer",
    Shape = "The rows are child rows of one aggregate (a team's members, HasMany(t => t.Members) on the team), the rule a method of its root refusing the change (Team.StepDown: Error.Conflict when no other lead is left). Any child's change writes the root's row: of two concurrent changes to two members one is refused as store.stale; retried, the rule refuses it. Not `for update` in an adapter (raw SQL a renamed column breaks at run time); with each row an aggregate of its own, two changes to two rows both commit.",
    Index = "the rule a method of the one `IAggregateRoot` whose child rows those are, whose version every change moves",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
public interface IAggregateRoot;

/// <summary>A repository exists only for an aggregate root. It's a port: declared in Application, implemented by an adapter.</summary>
public interface IRepository<TAggregate>
    where TAggregate : class, IAggregateRoot;

/// <summary>
/// Who changed an aggregate, and when, read from the audit: every committed write records the roots its saves wrote. Read
/// in the operation's own transaction and scope, so a tenant reads only its own history.
/// </summary>
[Brief("Who changed a record, and when",
    Shape = "OfAsync(the root's id) in a handler, read from the audit every write records, held to the operation's scope. No history table of the app's.",
    Index = "`IAggregateHistory.OfAsync(id, ct)` in a handler",
    Doc = "docs/postgres.md#Per operation")]
public interface IAggregateHistory
{
    /// <summary>
    /// The changes of the root keyed by <paramref name="id"/>, oldest first. <typeparamref name="TId"/> is the type of the root's
    /// key, which keys no other root, as an <see cref="IVersionedOperation{TId}"/>'s is: one uuid or integer column as stored,
    /// a typed id over one included, the roots whose history is kept.
    /// </summary>
    Task<IReadOnlyList<AggregateChange>> OfAsync<TId>(TId id, CancellationToken ct)
        where TId : notnull;
}

/// <summary>One committed write of an aggregate: when, by whom (the principal's subject), and through which operation.</summary>
public sealed record AggregateChange(DateTimeOffset At, string Subject, string Operation);
