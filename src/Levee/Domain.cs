namespace Levee;

/// <summary>An aggregate's root: the only thing a repository loads or saves, and changed only through its own methods (LEVEE007).</summary>
[Brief("State with rules of its own (an order, an account)",
    Shape = "An aggregate: its root an IAggregateRoot in Domain, changed only through its own methods, every part a complex type on it, loaded and saved through an IRepository<TAggregate> port its adapter implements.",
    Index = "an `IAggregateRoot` in Domain, saved through an `IRepository<TAggregate>` port",
    Doc = "LEVEE007")]
[Brief("A rule across several rows that concurrent changes mustn't break (a team keeps an admin), or work split across workers: where a row lock looks like the answer",
    Shape = "The rows the rule is about are parts of one aggregate (a team's members, a ComplexCollection(...).ToJson() on the team's row), the rule a method of its root that refuses the change (Team.Demote: Error.Conflict when no other admin is left). A change to any part writes the root's row, so of two concurrent changes to two parts one is refused as store.stale, and retried it reads the first's result and the rule refuses it. Not a `for update` in an adapter, raw SQL that a renamed column breaks only at run time; with each row an aggregate of its own, two changes to two rows both commit.",
    Index = "the rule in one `IAggregateRoot` holding those rows as its parts, whose version every change moves",
    Doc = "docs/postgres.md#Concurrency without a row lock")]
public interface IAggregateRoot;

/// <summary>A repository exists only for an aggregate root. It's a port: declared in Application, implemented by an adapter.</summary>
public interface IRepository<TAggregate>
    where TAggregate : class, IAggregateRoot;

/// <summary>
/// Who changed an aggregate, and when, read from the audit: every committed write records the roots its saves wrote. Read
/// in the operation's own transaction and scope, so a tenant reads only its own history.
/// </summary>
[Brief("Who changed a record, and when",
    Shape = "OfAsync(the root's id), in a handler: read from the audit every write already records, held to the operation's scope. No history table of the app's own.",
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
