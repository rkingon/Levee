namespace Levee;

/// <summary>An aggregate's root: the only thing a repository loads or saves, and changed only through its own methods (LEVEE007).</summary>
public interface IAggregateRoot;

/// <summary>A repository exists only for an aggregate root. It's a port: declared in Application, implemented by an adapter.</summary>
public interface IRepository<TAggregate>
    where TAggregate : class, IAggregateRoot;

/// <summary>
/// Who changed an aggregate, and when, read from the audit: every committed write records the roots its saves wrote. Read
/// in the operation's own transaction and scope, so a tenant reads only its own history.
/// </summary>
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
