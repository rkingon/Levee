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

    /// <summary>The scope key of the operations the grant is used in: <c>""</c> for an unscoped operation's, and for the provider's own. A platform operation has none.</summary>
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
    Shape = "A class implementing IProviderGrantStore, registered as a singleton IProviderGrantStore, that passes Levee.Testing's ProviderGrantStoreConformance.CheckAsync(store, another, ct) in the app's tests, another a second instance over the same storage: LeaseAsync answers an IProviderGrantLease exclusive across instances, re-read as it's had, and writes go only through it, fenced, so one that ran out writes nothing. Durable only when what it keeps outlives a restart; a refresh grant needs one that is.",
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

/// <summary>
/// A grant store that keeps, beside the grants, the key ring they're encrypted with: Levee.Http's ring when the app keeps it
/// nowhere else, so whatever reads the grants reads their keys too, and a new node never starts with a ring of its own. Data
/// Protection's repository in plain types, since Levee's core references no Data Protection; synchronous, as it's asked.
/// Levee's stores only: one of the app's keeps no ring, and the app says where its ring is kept.
/// </summary>
internal interface IProviderGrantRing
{
    /// <summary>Every element the ring holds (its keys, and their revocations), each as the XML it was added as.</summary>
    IReadOnlyList<string> Elements();

    /// <summary>Adds an element, under Data Protection's name for it. Nothing is ever changed or taken out.</summary>
    void Add(string name, string element);

    /// <summary>Where its owner finds the ring, to take a key out by hand: a table, by its schema.</summary>
    string Where();

    /// <summary>
    /// The ring held by this caller alone across every node until it's disposed, waiting while another holds it: what makes a
    /// ring's first key one node's, read and made under it, rather than one per node starting at once.
    /// </summary>
    Task<IAsyncDisposable> HoldAsync(CancellationToken ct);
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
    /// isn't kept is a grant lost. A write that fails (its lease ran out, its commit went unanswered) is tried once more under
    /// a lease of its own, written only if the grant is still the one the refresh spent; past that, it's the store's failure,
    /// answered transient, and the grant the vendor rotated is lost.
    /// </summary>
    public static async Task<Result<T>> FreshAsync<T>(IProviderGrantStore store, ProviderGrantKey key, TimeSpan hold, Func<byte[]?, T?> fresh,
        Func<byte[]?, Task<(Result<T> Answer, byte[]? Keep, bool Write)>> refresh, CancellationToken ct)
        where T : class
    {
        if (fresh(await store.ReadAsync(key, ct)) is { } kept)
        {
            return kept;
        }
        byte[]? spent;
        Result<T> answer;
        byte[]? keep;
        // Let go before a second lease is had: one that failed to write may still hold it.
        await using (var lease = await store.LeaseAsync(key, hold, ct))
        {
            if (fresh(lease.Grant) is { } refreshed)
            {
                return refreshed;
            }
            spent = lease.Grant;
            bool write;
            (answer, keep, write) = await refresh(spent);
            if (!write || await WrittenAsync(lease, keep))
            {
                return answer;
            }
        }
        await using (var again = await store.LeaseAsync(key, hold, CancellationToken.None))
        {
            // Kept already: the first write committed and its answer was lost.
            if (Same(again.Grant, keep))
            {
                return answer;
            }
            if (Same(again.Grant, spent) && await again.WriteAsync(keep, CancellationToken.None))
            {
                return answer;
            }
        }
        return Error.Unavailable(LeveeErrors.StoreUnavailable,
            $"{key}'s grant was refreshed and couldn't be kept: the store refused its write twice, or another refreshed it meanwhile.");
    }

    /// <summary>A write, its failure (a store's transient exception as much as a refusal) left to the second lease to recover.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever the first write threw, the second lease reads what it left and decides.")]
    private static async Task<bool> WrittenAsync(IProviderGrantLease lease, byte[]? keep)
    {
        try
        {
            return await lease.WriteAsync(keep, CancellationToken.None);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool Same(byte[]? kept, byte[]? spent) =>
        kept is null ? spent is null : spent is not null && kept.AsSpan().SequenceEqual(spent);
}
