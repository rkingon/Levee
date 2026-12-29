namespace Levee;

/// <summary>
/// What a provider action's kept answers are under besides their request: a token per account and one per request, each
/// replaced by a forget. Random, never a count, so a forget rolled back is never made again by a later one, and an answer kept
/// under a token no longer read is never looked up again, whatever the store or any process's memory still holds.
/// Levee.EntityFrameworkCore's reads them in the operation's own transaction, forgets in it, and refreshes beside it;
/// Levee.Http's in-memory one is a test's.
/// </summary>
internal interface IKeptTokens
{
    /// <summary>
    /// The tokens <paramref name="account"/> and <paramref name="request"/> are kept under now, read in the operation's own
    /// transaction in one statement with whether <paramref name="loaded"/>, the sealed credential the operation loaded, is still
    /// its row's; or why they couldn't be read, in which case nothing is looked up or kept, and the transaction goes on.
    /// </summary>
    Task<Result<KeptTokens>> ReadAsync(ICallContext call, byte[] account, byte[] request, ISealed? loaded, CancellationToken ct);

    /// <summary>
    /// Replaces <paramref name="account"/>'s token, or, with <paramref name="request"/>, that request's, in the operation's own
    /// transaction: it holds once that commits, and not at all if it rolls back.
    /// </summary>
    Task ForgetAsync(ICallContext call, byte[] account, byte[]? request, CancellationToken ct);

    /// <summary>
    /// Replaces <paramref name="request"/>'s token, committed at once apart from the operation, only where both tokens are
    /// still <paramref name="seen"/>: the new one, which a fresh answer is kept under, or null where a forget moved either.
    /// </summary>
    Task<Result<Guid?>> RefreshAsync(ICallContext call, byte[] account, byte[] request, KeptTokens seen, CancellationToken ct);
}

/// <summary>
/// An account's token and a request's, as <see cref="IKeptTokens.ReadAsync"/> read them, and whether the credential the
/// operation loaded was still its row's as they were read: where it wasn't (a forget and a new credential committed since it
/// was loaded, which a read-committed write sees), what's under the tokens may be answered, but an answer its old
/// credential gets is never kept under them.
/// </summary>
internal readonly record struct KeptTokens(Guid Account, Guid Request, bool Current = true);

/// <summary>
/// A provider's actions whose answers are kept, registered by Levee.Http as its typed client is: what the database's start
/// check knows a kept send will need (the installation's secret, the tokens), before the first one is sent.
/// </summary>
internal sealed record KeptActions(string Provider, IReadOnlyList<string> Actions);

/// <summary>
/// Where a provider action's sealed answers are kept: the store a unit of work's package registers (Postgres's, over
/// HybridCache), apart from <see cref="IReadCache"/> so what a test registers for one never stands in for the other.
/// </summary>
internal interface IKeptStore
{
    /// <summary>The sealed answer under <paramref name="key"/>, or null; a store that fails is logged by its type alone and answered null.</summary>
    ValueTask<string?> GetAsync(string key, CancellationToken ct);

    /// <summary>
    /// Keeps a sealed answer for <paramref name="expiry"/>: in the app's <c>IDistributedCache</c> alone where it registers one, so
    /// every process reads the one copy and a later answer replaces it for all; in this process's memory where it registers none.
    /// </summary>
    ValueTask SetAsync(string key, string sealedAnswer, TimeSpan expiry, CancellationToken ct);

    /// <summary>Removes what's kept under <paramref name="key"/>, wherever it's kept.</summary>
    ValueTask RemoveAsync(string key, CancellationToken ct);
}
