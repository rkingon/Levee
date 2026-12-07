using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The app's row a connection's OAuth grant is kept for, named as a sealed credential's row is (<see cref="SealedSlot"/>):
/// its database, the schema its table resolves to, its table and its one-UUID key, made by Levee from the model, never by a
/// string of the app's.
/// </summary>
internal sealed record OAuthConnectionRow(string Database, string Schema, string Table, Guid Key)
{
    public string Connection => $"{Schema}.{Table}/{Key:D}";
}

/// <summary>Which grant: the provider, and the connection's row. The scope is the operation's, never part of what's passed.</summary>
internal sealed record OAuthGrantKey
{
    private OAuthGrantKey(string provider, OAuthConnectionRow row)
    {
        Provider = provider;
        Row = row;
    }

    public string Provider { get; }

    public OAuthConnectionRow Row { get; }

    public string Connection => Row.Connection;

    public static OAuthGrantKey Of(string provider, OAuthConnectionRow row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(row);
        return new(provider, row);
    }

    public override string ToString() => $"{Provider} {Connection}";
}

internal enum OAuthGrantState
{
    /// <summary>Never consented, or disconnected.</summary>
    None,

    Connected,

    /// <summary>A refresh is under way under a live claim.</summary>
    Refreshing,

    /// <summary>
    /// Its refresh token may have reached the vendor without an answer that could be kept (or the vendor refused it): sent
    /// again it's a reuse a vendor may answer by revoking the grant (RFC 9700 §4.14.2), so only a new consent connects it.
    /// </summary>
    Spent,
}

/// <summary>A grant as a ledger keeps it: its tokens ciphertext, and never its refresh token, which only a claim hands out.</summary>
internal sealed record OAuthGrantRow(long Generation, long Issuance, OAuthGrantState State, byte[]? Access, TimeSpan? AccessFor);

/// <summary>
/// Tokens as a ledger is handed them, sealed. <paramref name="AccessLeft"/> is what's left of the access token's life (null
/// where the vendor gave none), asked by the ledger as it submits the write, so time spent reaching the store isn't kept as life.
/// </summary>
internal sealed record OAuthSealedTokens(byte[]? Access, Func<TimeSpan?> AccessLeft, byte[]? Refresh);

internal enum OAuthRefreshFound
{
    /// <summary>The caller's: committed before anything is exchanged, its refresh token handed to it alone.</summary>
    Claimed,

    /// <summary>Another issuance than the caller read, still usable: sent instead, nothing exchanged.</summary>
    Newer,

    InFlight,

    Spent,

    /// <summary>The consent changed since the caller read it (a reconnect, a disconnect): nothing of the caller's goes to it.</summary>
    Changed,

    None,
}

/// <summary>How a refresh's claim was found, as a ledger answers it: ciphertext, its access token only when <see cref="OAuthRefreshFound.Newer"/>.</summary>
internal sealed record OAuthRefreshBegun(OAuthRefreshFound Found, Guid? Claim, byte[]? Refresh, long Generation, long Issuance, byte[]? Access, TimeSpan? AccessFor);

internal enum OAuthRefreshOutcome
{
    /// <summary>The vendor answered tokens: kept, a refresh token it didn't rotate kept as it was.</summary>
    Refreshed,

    /// <summary>Nothing reached the vendor: the refresh token wasn't spent, and is the next claim's.</summary>
    Unsent,

    /// <summary>It may have reached the vendor with no answer that could be kept, or the vendor refused it.</summary>
    Spent,
}

/// <summary>
/// Where connections' OAuth grants are kept between nodes, each change committed in a transaction of its own beside the
/// operation's (a disconnect, in the operation's own), held to the operation's scope. What it keeps of a token is
/// ciphertext: <see cref="OAuthGrants"/> seals before it's handed anything. Levee.EntityFrameworkCore's, registered by
/// <c>AddLeveePostgres</c>; one in memory, for tests.
/// </summary>
internal interface IOAuthGrantLedger
{
    /// <summary>Whether what it keeps outlives a restart and is the same on every node: a rotated refresh token lost is a grant lost.</summary>
    bool Durable { get; }

    Task<OAuthGrantRow?> ReadAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct);

    /// <summary>The code's digest recorded and a consent's turn taken, in one commit: the turn, or null when the code was recorded before.</summary>
    Task<long?> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The consent's tokens kept, as generation <paramref name="turn"/>, only while that turn is the one pending: true when
    /// written now, or already (an answer lost); false when a newer consent or a disconnect came since.
    /// </summary>
    Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct);

    /// <summary>A refresh claimed and committed before the exchange, for <paramref name="lease"/> by the store's clock; or how it was found.</summary>
    Task<OAuthRefreshBegun> BeginRefreshAsync(OAuthGrantKey key, long generation, long issuance, TimeSpan lease, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The refresh's end under its claim, only while its lease is live: true when written now, or already under the same
    /// claim (an answer lost), nothing applied again; false otherwise, and nothing written.
    /// </summary>
    Task<bool> EndRefreshAsync(OAuthGrantKey key, Guid claim, OAuthRefreshOutcome outcome, OAuthSealedTokens? tokens, OperationContext call, CancellationToken ct);

    /// <summary>The grant forgotten, in the operation's own transaction: committed, or rolled back, with its write.</summary>
    Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct);
}

/// <summary>Seals and opens a grant's tokens under purposes: the app's Data Protection key ring, in the package that references it.</summary>
internal interface IOAuthGrantSeal
{
    byte[] Seal(string[] purposes, byte[] plain);

    byte[] Open(string[] purposes, byte[] ciphertext);
}

/// <summary>A provider whose connections are consented to and refreshed through Levee's grants: what the start checks key on.</summary>
internal sealed record OAuthGrantUse(string Provider);

/// <summary>A vendor's token, which prints as nothing.</summary>
internal sealed class OAuthToken(string value)
{
    public string Value { get; } = value;

    public override string ToString() => "[oauth token]";
}

/// <summary>
/// What the vendor answered: <paramref name="AnsweredAt"/> is <see cref="TimeProvider.GetTimestamp"/> as it answered, so a
/// write made later keeps what's left of <paramref name="Lifetime"/>, never all of it.
/// </summary>
internal sealed record OAuthIssued(OAuthToken Access, TimeSpan? Lifetime, OAuthToken? Refresh, long AnsweredAt);

/// <summary>
/// A grant as a send reads it: the consent it's under, the issuance of its access token, and how that token opened.
/// <paramref name="AccessFor"/> is from <paramref name="ReadAt"/>, so it ages by elapsed time.
/// </summary>
internal sealed record OAuthGrant(OAuthGrantKey Key, long Generation, long Issuance, OAuthGrantState State, OAuthToken? Access, TimeSpan? AccessFor,
    long ReadAt, SealedOutcome Opened)
{
    /// <summary>An access token to send: opened, and at least <paramref name="skew"/> from its end, if it has one.</summary>
    public bool Usable(TimeProvider time, TimeSpan skew) =>
        Access is not null && (AccessFor is not { } left || left - time.GetElapsedTime(ReadAt) > skew);
}

/// <summary>A refresh claimed: its refresh token, to hand to the wire once, under the consent it was claimed in.</summary>
internal sealed record OAuthRefreshClaim(OAuthGrantKey Key, Guid Claim, long Generation, OAuthToken Refresh);

/// <summary>
/// How a refresh was found: <see cref="Claim"/> when <see cref="OAuthRefreshFound.Claimed"/>, <see cref="Newer"/> when
/// <see cref="OAuthRefreshFound.Newer"/>. A claimed refresh token that doesn't open is let go unsent, and answered as
/// <see cref="Opened"/>.
/// </summary>
internal sealed record OAuthRefresh(OAuthRefreshFound Found, OAuthRefreshClaim? Claim, OAuthGrant? Newer, SealedOutcome Opened = SealedOutcome.Opened);

/// <summary>
/// Connections' OAuth grants as a send has them: tokens sealed before the ledger is handed them, under purposes binding
/// each to its database, row, scope, provider, consent and part, so ciphertext copied anywhere else doesn't open; the
/// scope the operation's, refused for a platform operation (every tenant's) and at a parent's level.
/// </summary>
internal sealed class OAuthGrants(IOAuthGrantLedger ledger, IOAuthGrantSeal seal, TimeProvider time)
{
    public const string Purpose = "Levee.OAuthGrant.v1";

    // Disconnected in a unit not yet ended: its row is locked by that unit's own transaction, so a beside read would see the
    // grant as it was, and a beside write would wait on the unit that's waiting on it.
    private static readonly ConditionalWeakTable<object, HashSet<(string Scope, OAuthGrantKey Key)>> Disconnected = [];

    public async Task<OAuthGrant> ReadAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        if (DisconnectedHere(call, scope, key))
        {
            return None(key, 0);
        }
        // Stamped before it's sent: an answer delivered late reads no fresher than the store had it.
        var read = time.GetTimestamp();
        var row = await ledger.ReadAsync(key, call, ct);
        if (row is null)
        {
            return None(key, read);
        }
        var (access, opened) = Open(key, scope, row.Generation, Part.Access, row.Access);
        return new OAuthGrant(key, row.Generation, row.Issuance, row.State, access, row.AccessFor, read, opened);
    }

    /// <summary>The code recorded as spent before it's handed over: the consent's turn, or null when it was recorded before.</summary>
    public Task<long?> BeginConsentAsync(OAuthGrantKey key, string code, OperationContext call, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (DisconnectedHere(call, Scope(key, call), key))
        {
            throw new InvalidOperationException(OAuthGrantChecks.ConsentAfterDisconnect.Format(call.Descriptor.Name, key.Provider));
        }
        return ledger.BeginConsentAsync(key, SHA256.HashData(Encoding.UTF8.GetBytes(code)), call, ct);
    }

    /// <summary>The consent's tokens kept as generation <paramref name="turn"/>: false when a newer consent or a disconnect came since.</summary>
    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthIssued issued, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(issued);
        var scope = Scope(key, call);
        return KeepAsync(call, scope, key, () => ledger.EndConsentAsync(key, turn, Sealed(key, scope, turn, issued), call, CancellationToken.None));
    }

    /// <summary>
    /// A refresh of <paramref name="read"/>'s issuance, claimed and committed before anything is exchanged; or the newer
    /// issuance to send instead, or why there's none. Never a claim for another consent than the one read.
    /// </summary>
    public async Task<OAuthRefresh> BeginRefreshAsync(OAuthGrant read, TimeSpan lease, OperationContext call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var key = read.Key;
        var scope = Scope(key, call);
        if (DisconnectedHere(call, scope, key))
        {
            return new OAuthRefresh(OAuthRefreshFound.Changed, null, null);
        }
        var at = time.GetTimestamp();
        var begun = await ledger.BeginRefreshAsync(key, read.Generation, read.Issuance, lease, call, ct);
        switch (begun.Found)
        {
            case OAuthRefreshFound.Claimed:
                var (refresh, opened) = Open(key, scope, begun.Generation, Part.Refresh, begun.Refresh);
                if (refresh is null)
                {
                    // Never handed to the wire, so not spent: the next claim's, once its ring reaches the key.
                    await ledger.EndRefreshAsync(key, begun.Claim!.Value, OAuthRefreshOutcome.Unsent, null, call, CancellationToken.None);
                    return new OAuthRefresh(OAuthRefreshFound.Claimed, null, null, opened == SealedOutcome.Opened ? SealedOutcome.Unreadable : opened);
                }
                return new OAuthRefresh(OAuthRefreshFound.Claimed, new OAuthRefreshClaim(key, begun.Claim!.Value, begun.Generation, refresh), null);
            case OAuthRefreshFound.Newer:
                var (access, accessOpened) = Open(key, scope, begun.Generation, Part.Access, begun.Access);
                return new OAuthRefresh(OAuthRefreshFound.Newer, null,
                    new OAuthGrant(key, begun.Generation, begun.Issuance, OAuthGrantState.Connected, access, begun.AccessFor, at, accessOpened));
            default:
                return new OAuthRefresh(begun.Found, null, null);
        }
    }

    /// <summary>
    /// The refresh's end, whatever its caller does now: a write that throws is made once more under the same claim. False
    /// when it couldn't be kept (its lease ran out, the consent changed): what was issued is still the claimer's to send.
    /// </summary>
    public Task<bool> EndRefreshAsync(OAuthRefreshClaim claim, OAuthRefreshOutcome outcome, OAuthIssued? issued, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (outcome == OAuthRefreshOutcome.Refreshed && issued is null)
        {
            throw new ArgumentNullException(nameof(issued), "A refresh the vendor answered keeps what it issued.");
        }
        var scope = Scope(claim.Key, call);
        return KeepAsync(call, scope, claim.Key, () => ledger.EndRefreshAsync(claim.Key, claim.Claim, outcome,
            outcome == OAuthRefreshOutcome.Refreshed ? Sealed(claim.Key, scope, claim.Generation, issued!) : null, call, CancellationToken.None));
    }

    public async Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        await ledger.DisconnectAsync(key, call, ct);
        var keys = Disconnected.GetOrCreateValue(call.Unit!);
        lock (keys)
        {
            keys.Add((scope, key));
        }
    }

    /// <summary>
    /// A write after the vendor answered, sealed again on each attempt so what's left of the token's lifetime is what's kept;
    /// tried once more when it throws, since a first that failed before its commit wrote nothing, and one whose commit's
    /// answer was lost is acknowledged by the second without being applied again.
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Whatever the first write threw, the second under the same fence decides.")]
    private static async Task<bool> KeepAsync(OperationContext call, string scope, OAuthGrantKey key, Func<Task<bool>> write)
    {
        if (DisconnectedHere(call, scope, key))
        {
            return false;
        }
        try
        {
            return await write();
        }
        catch (Exception)
        {
            // Disconnected meanwhile, by the same unit: its row is locked by that unit's transaction.
            return !DisconnectedHere(call, scope, key) && await write();
        }
    }

    private OAuthSealedTokens Sealed(OAuthGrantKey key, string scope, long generation, OAuthIssued issued)
    {
        TimeSpan? Left() => issued.Lifetime is { } lifetime ? lifetime - time.GetElapsedTime(issued.AnsweredAt) : null;
        // Ended while its write was recovered: kept as none, so the next send refreshes rather than send one that's ended.
        var access = Left() is { } left && left <= TimeSpan.Zero ? null : Seal(key, scope, generation, Part.Access, issued.Access);
        return new OAuthSealedTokens(access, Left, issued.Refresh is { } refresh ? Seal(key, scope, generation, Part.Refresh, refresh) : null);
    }

    private byte[] Seal(OAuthGrantKey key, string scope, long generation, Part part, OAuthToken token)
    {
        var plain = Encoding.UTF8.GetBytes(token.Value);
        try
        {
            return seal.Seal(Purposes(key, scope, generation, part), plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private (OAuthToken? Token, SealedOutcome Opened) Open(OAuthGrantKey key, string scope, long generation, Part part, byte[]? ciphertext)
    {
        if (ciphertext is null)
        {
            return (null, SealedOutcome.Opened);
        }
        byte[]? plain = null;
        try
        {
            plain = seal.Open(Purposes(key, scope, generation, part), ciphertext);
            return (new OAuthToken(Encoding.UTF8.GetString(plain)), SealedOutcome.Opened);
        }
        catch (CryptographicException e)
        {
            return (null, SealedOpen.Unreachable(e) ? SealedOutcome.Unreachable : SealedOutcome.Unreadable);
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    // Each its own purpose, never joined: a schema or a scope with a separator in it would otherwise name another's.
    internal static string[] Purposes(OAuthGrantKey key, string scope, long generation, Part part) =>
    [
        Purpose, key.Row.Database, key.Row.Schema, key.Row.Table, key.Row.Key.ToString("D"), scope, key.Provider,
        generation.ToString(System.Globalization.CultureInfo.InvariantCulture), part == Part.Access ? "access" : "refresh",
    ];

    internal enum Part
    {
        Access,
        Refresh,
    }

    private static OAuthGrant None(OAuthGrantKey key, long read) => new(key, 0, 0, OAuthGrantState.None, null, null, read, SealedOutcome.Opened);

    private static bool DisconnectedHere(OperationContext call, string scope, OAuthGrantKey key)
    {
        if (call.Unit is not { } unit || !Disconnected.TryGetValue(unit, out var keys))
        {
            return false;
        }
        lock (keys)
        {
            return keys.Contains((scope, key));
        }
    }

    /// <summary>The scope the grant is kept under: the operation's whole key, <c>""</c> for an unscoped one's.</summary>
    private static string Scope(OAuthGrantKey key, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(call);
        var name = call.Descriptor.Name;
        if (call.Scope.Parent is not null)
        {
            throw new InvalidOperationException(OAuthGrantChecks.AtParentLevel.Format(name, key.Provider));
        }
        if (call.Scope.Platform)
        {
            throw new InvalidOperationException(OAuthGrantChecks.Platform.Format(name, key.Provider));
        }
        if (call.Unit is null)
        {
            throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(name, key.Provider));
        }
        return call.Scope.Key ?? "";
    }
}

internal static class OAuthGrantChecks
{
    private const string Area = "Vendor calls";

    public static readonly RunTimeCheck Platform = new(Area,
        "{0} reached {1}'s OAuth grant for a connection, but it's a platform operation, whose scope is every tenant's, and a grant is kept "
        + "in one scope. Fix: send it from an operation in the connection's own scope (an IScopedOperation whose ScopeKey is the connection's "
        + "tenant), or Unscoped = true for a connection no tenant owns.");

    public static readonly RunTimeCheck AtParentLevel = new(Area,
        "{0} reached {1}'s OAuth grant for a connection at a parent's level (Level = ScopeLevel.Parent), where no partition's grant is kept. "
        + "Fix: send it from an operation in the connection's own partition.");

    public static readonly RunTimeCheck NoUnit = new(Area,
        "{0} reached {1}'s OAuth grant for a connection from where no unit of work keeps it (a subscription's). Fix: send it from an "
        + "operation's handler, declared Effects.External.");

    public static readonly RunTimeCheck ConsentAfterDisconnect = new(Area,
        "{0} took a consent for {1}'s OAuth grant for a connection after disconnecting it in the same operation, whose transaction holds "
        + "the grant until it ends. Fix: take the consent in an operation of its own, the callback's, once the disconnect has committed.");

    public static readonly StartupCheck NoStore = new(Area,
        "{0} by each connection's OAuth grant, and no store of Levee's keeps grants between nodes here. Fix: compose the app's database "
        + "with AddLeveePostgres<<YourDbContext>>() in every Host that sends to {1}.");

    public static readonly StartupCheck NotDurable = new(Area,
        "{0} by each connection's OAuth grant, kept here in a store that a restart loses (one in memory, a test's), and a rotated refresh "
        + "token lost is a grant lost. Fix: compose the app's database with AddLeveePostgres<<YourDbContext>>(); keep the in-memory store to tests.");
}

/// <summary>A Host whose providers authenticate by connections' grants has a ledger that keeps them between nodes, and across restarts.</summary>
internal sealed class OAuthGrantStoreAtStart : IStartCheck
{
    public static readonly OAuthGrantStoreAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var providers = services.GetServices<OAuthGrantUse>().Select(u => u.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (providers.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        var named = providers.Count == 1 ? $"{providers[0]} authenticates" : $"{string.Join(", ", providers)} authenticate";
        return Task.FromResult<IReadOnlyList<string>>(services.GetService<IOAuthGrantLedger>() switch
        {
            null => [OAuthGrantChecks.NoStore.Format(named, string.Join(", ", providers))],
            IOAuthGrantLedger { Durable: false } => [OAuthGrantChecks.NotDurable.Format(named)],
            _ => [],
        });
    }
}
