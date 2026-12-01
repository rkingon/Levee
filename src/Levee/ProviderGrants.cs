namespace Levee;

/// <summary>
/// Which grant a vendor's token is had by: the provider, the connection the app keeps it under, and the scope of the
/// operations that use it. Levee makes each from the request and the operation sending it, never from a string of the
/// app's, so a tenant's token can't be sent on another's call, and two keys are one grant only when all three are equal.
/// </summary>
public sealed class ProviderGrantKey : IEquatable<ProviderGrantKey>
{
    internal ProviderGrantKey(string provider, string? connection, string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(scope);
        Provider = provider;
        Connection = connection;
        Scope = scope;
    }

    /// <summary>The provider's name, as <c>[Provider]</c> declares it.</summary>
    public string Provider { get; }

    /// <summary>The app's id for the connection (a tenant's own grant), or null for the provider's own.</summary>
    public string? Connection { get; }

    /// <summary>The scope key of the operations the grant is used in: <c>""</c> for an unscoped or a platform operation's, and for the provider's own.</summary>
    public string Scope { get; }

    public bool Equals(ProviderGrantKey? other) =>
        other is not null && string.Equals(Provider, other.Provider, StringComparison.Ordinal)
        && string.Equals(Connection, other.Connection, StringComparison.Ordinal) && string.Equals(Scope, other.Scope, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ProviderGrantKey);

    public override int GetHashCode() => HashCode.Combine(Provider, Connection, Scope);

    public override string ToString() => $"{Provider} {Connection ?? "(its own)"} in {(Scope.Length == 0 ? "no scope" : Scope)}";
}

/// <summary>
/// Where a vendor's OAuth grants are kept between processes: a connection's refresh token, and the access token last had by
/// it, so every node sends the one token and only one refreshes. What it keeps is opaque to it, and written only under a
/// lease that's one node's at a time, re-read as it's had, and fenced, so a lease that ran out writes nothing.
/// Levee.EntityFrameworkCore's, registered by <c>AddLeveePostgres</c>, keeps them in Levee's schema; a store of the app's
/// replaces it, and holds what <c>ProviderGrantStoreConformance</c> (Levee.Testing) checks.
/// </summary>
[Brief("A store for vendors' OAuth grants other than Postgres (a shared cache)",
    Shape = "A class implementing IProviderGrantStore, registered as a singleton IProviderGrantStore, that passes Levee.Testing's ProviderGrantStoreConformance.CheckAsync(store) in the app's tests: LeaseAsync answers an IProviderGrantLease exclusive across instances, re-read as it's had, and writes go only through it, fenced, so one that ran out writes nothing. Durable only when what it keeps outlives a restart; a refresh grant needs one that is.",
    Index = "`IProviderGrantStore`, held by `ProviderGrantStoreConformance.CheckAsync`",
    Doc = "docs/providers.md#Where a grant is kept")]
public interface IProviderGrantStore
{
    /// <summary>
    /// Whether what it keeps outlives a process's restart and is the same on every node. A refresh grant needs one that is: a
    /// refresh token rotated and then lost is a grant the vendor won't refresh again, and the app's start refuses one that isn't.
    /// </summary>
    bool Durable { get; }

    /// <summary>The grant kept under <paramref name="key"/>, or null when there's none.</summary>
    Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct);

    /// <summary>
    /// The lease on <paramref name="key"/>'s grant, once it's this caller's alone across every instance of the store: waits
    /// while another holds it, and gets it when that one ends or has held it for its whole <paramref name="hold"/>. The
    /// grant is read again as it's had, so a caller that waited sees what the one before it wrote.
    /// </summary>
    Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct);
}

/// <summary>One caller's lease on a grant: what was kept as it was had, and its one write. Disposed, it's let go.</summary>
public interface IProviderGrantLease : IAsyncDisposable
{
    /// <summary>The grant kept as the lease was had, or null when there was none.</summary>
    byte[]? Grant { get; }

    /// <summary>
    /// Keeps <paramref name="grant"/> in place of what was there, or forgets it when null, and lets the lease go. False, and
    /// nothing written, when the lease ran out first: another may have had it since and written a newer grant.
    /// </summary>
    Task<bool> WriteAsync(byte[]? grant, CancellationToken ct);
}

/// <summary>
/// A provider whose OAuth grant is a connection's (refreshed, not had again from the client alone), registered by
/// Levee.Http's <c>AddLeveeOAuth</c>: what the start checks know needs a store that's durable, and installed.
/// </summary>
internal sealed record ProviderGrantUse(string Provider);

/// <summary>
/// How a grant is refreshed across every node with one exchange: read; if it's stale, lease it and read it again, since the
/// node before may have refreshed it while this one waited; only then exchange, and write what came back through the lease.
/// Levee.Http's tokens and Levee.Testing's conformance check run the same steps, so a store is checked as it's used.
/// </summary>
internal static class ProviderGrantLeases
{
    /// <summary>
    /// The grant under <paramref name="key"/> fresh enough to use: as kept, when <paramref name="fresh"/> says it is, or
    /// refreshed by <paramref name="refresh"/> under the lease and kept. A refresh answers the grant to keep (null to forget
    /// it) and what to answer the caller; it runs to its end whatever its caller does, since a rotated refresh token that
    /// isn't kept is a grant lost. A write the lease ran out before is the store's failure, answered transient.
    /// </summary>
    public static async Task<Result<T>> FreshAsync<T>(IProviderGrantStore store, ProviderGrantKey key, TimeSpan hold, Func<byte[]?, T?> fresh,
        Func<byte[]?, Task<(Result<T> Answer, byte[]? Keep, bool Write)>> refresh, CancellationToken ct)
        where T : class
    {
        if (fresh(await store.ReadAsync(key, ct)) is { } kept)
        {
            return kept;
        }
        await using var lease = await store.LeaseAsync(key, hold, ct);
        if (fresh(lease.Grant) is { } refreshed)
        {
            return refreshed;
        }
        var (answer, keep, write) = await refresh(lease.Grant);
        if (write && !await lease.WriteAsync(keep, CancellationToken.None))
        {
            return Error.Unavailable(LeveeErrors.StoreUnavailable,
                $"{key}'s grant was refreshed after its lease ran out, so it wasn't kept: the store's lease is shorter than the exchange took.");
        }
        return answer;
    }
}
