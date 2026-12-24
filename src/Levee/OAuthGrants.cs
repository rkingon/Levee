using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The app's row a connection's OAuth grant is kept for, named as a sealed credential's row is (<see cref="SealedSlot"/>):
/// its database, the schema its table resolves to, its table and its one-UUID key, made by Levee from the model, never by a
/// string of the app's; and the grant's own UUID, made as the row was, so a row made again under the same key starts with none.
/// </summary>
internal sealed record OAuthConnectionRow(string Database, string Schema, string Table, Guid Key, Guid Grant)
{
    /// <summary>The row, as a send's record and span name it.</summary>
    public string Connection => $"{Schema}.{Table}/{Key:D}";

    /// <summary>The grant, as the ledger keys it.</summary>
    public string Kept => $"{Connection}/{Grant:D}";
}

/// <summary>Which grant: the provider, and the connection's row. The scope is the operation's, never part of what's passed.</summary>
internal sealed record OAuthGrantKey
{
    private OAuthGrantKey(string provider, OAuthConnectionRow row, string? holder)
    {
        Provider = provider;
        Row = row;
        Holder = holder;
    }

    public string Provider { get; }

    public OAuthConnectionRow Row { get; }

    /// <summary>The row's holder (<c>EnableScopeHolderIsolation</c>), which its tokens are sealed under; null for none.</summary>
    public string? Holder { get; }

    public string Connection => Row.Kept;

    public static OAuthGrantKey Of(string provider, OAuthConnectionRow row, string? holder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(row);
        return new(provider, row, holder);
    }

    public override string ToString() => $"{Provider} {Connection}";
}

/// <summary>
/// Tokens as a ledger is handed them, sealed. <paramref name="AccessLeft"/> is what's left of the access token's life (null
/// where the vendor gave none), asked by the ledger as it submits the write, so time spent reaching the store isn't kept as life.
/// </summary>
internal sealed record OAuthSealedTokens(byte[]? Access, Func<TimeSpan?> AccessLeft, byte[]? Refresh);

/// <summary>A consent's turn, taken as its code was recorded, and the home its tokens are sealed under.</summary>
internal sealed record OAuthConsentTurn(long Turn, string Home);

/// <summary>What recording a consent's code answered: a turn, or none and why. The code is spent either way.</summary>
internal abstract record OAuthConsentBegun
{
    private OAuthConsentBegun()
    {
    }

    public sealed record Taken(OAuthConsentTurn Consent) : OAuthConsentBegun;

    /// <summary>The code was recorded before, in this scope or another.</summary>
    public sealed record Delivered : OAuthConsentBegun;

    /// <summary>The row the handle was loaded from was removed, or given another grant, since.</summary>
    public sealed record Retired : OAuthConsentBegun;

    public OAuthConsentTurn? Turn => (this as Taken)?.Consent;
}

/// <summary>What a callback's finish of its attempt answered: taken and its code recorded, or why not.</summary>
internal abstract record OAuthAttemptFinished
{
    private OAuthAttemptFinished()
    {
    }

    public sealed record Taken(OAuthConsentBegun Begun) : OAuthAttemptFinished;

    /// <summary>No longer waiting for the callback: ended, begun again, disconnected, changed hands, or finished by another.</summary>
    public sealed record Gone : OAuthAttemptFinished;

    /// <summary>
    /// Held by another transaction still open (a later begin replacing it, or another callback finishing it), never waited for:
    /// nothing is spent, and the same callback finishes it yet where that one rolls back.
    /// </summary>
    public sealed record Busy : OAuthAttemptFinished;
}

/// <summary>
/// A consent begun, as the ledger keeps it: its own id, its state's digest, who began it, the client and redirect URI its
/// authorization request named, when it ends, and its PKCE verifier sealed under all of them.
/// </summary>
internal sealed record OAuthAttempt(Guid Id, byte[] StateDigest, OAuthAttemptCaller Caller, string ClientId, string RedirectUri, DateTimeOffset Until, byte[] Verifier);

/// <summary>
/// Who begins an attempt, and so who alone finishes it: the subject; and for a person consenting for a holder they don't hold,
/// that it's so, the sign-in, and the access word of the operation that began it. An ordinary attempt is the subject's alone,
/// whichever sign-in, as before.
/// </summary>
internal sealed record OAuthAttemptCaller(string Subject, bool Consenting, string? Session, string? Access)
{
    public static OAuthAttemptCaller Of(OperationContext call) => call.Scope.Consenting
        ? new(call.Principal.Subject, true,
            call.Principal is ISessionPrincipal { SessionId: { } session } && !string.IsNullOrWhiteSpace(session) ? session
                : throw new InvalidOperationException($"{call.Descriptor.Name} consents for a holder, and its caller names no sign-in: the dispatcher refuses it before it runs."),
            call.Descriptor.Access)
        : new(call.Principal.Subject, false, null, null);
}

/// <summary>The attempt a callback's state names, as its caller may finish it: its row, that row's holder, and what it was begun with.</summary>
internal sealed record OAuthAttemptFound(OAuthConnectionRow Row, string? RowHolder, Guid Id, string ClientId, string RedirectUri, byte[] Verifier, DateTimeOffset Until);

/// <summary>What a send asks the store as it has a grant's token.</summary>
internal abstract record OAuthAsk
{
    private OAuthAsk()
    {
    }

    /// <summary>A call's first: it holds no consent yet.</summary>
    public sealed record Fresh : OAuthAsk;

    /// <summary>The consent the call holds, after a wait or the vendor's 401, and the issuance the vendor refused where it did.</summary>
    public sealed record Held(long Generation, long? Refused) : OAuthAsk;
}

/// <summary>How a claimed refresh ended at the vendor, as its end is written: tokens sealed.</summary>
internal abstract record OAuthEnd
{
    private OAuthEnd()
    {
    }

    /// <summary>The vendor answered tokens: kept, a refresh token it didn't rotate kept as it was.</summary>
    public sealed record Refreshed(OAuthSealedTokens Tokens) : OAuthEnd;

    /// <summary>Nothing reached the vendor, or the wire's own answer refused the client: the refresh token is the next claim's.</summary>
    public sealed record Unsent : OAuthEnd;

    /// <summary>It may have reached the vendor with no answer that could be kept, or the vendor refused it.</summary>
    public sealed record Spent : OAuthEnd;
}

/// <summary>
/// The store's decision, as a ledger decodes it: one variant per <c>levee_oauth_verdict</c>, each with exactly what it carries,
/// tokens as ciphertext under <c>Home</c>. Consumed only through <see cref="Match{T}"/>, so a variant added is one every
/// consumer is made to handle.
/// </summary>
internal abstract record OAuthDecided
{
    private OAuthDecided()
    {
    }

    /// <summary>Send this token now: the consent stands, and it's live.</summary>
    public sealed record Send(string Home, long Generation, long Issuance, byte[] Access, TimeSpan? AccessFor) : OAuthDecided;

    /// <summary>The caller's refresh, committed before anything is exchanged: its refresh token, and how it's ended.</summary>
    public sealed record Claimed(string Home, long Generation, Guid Claim, byte[] Refresh, IOAuthGrantEnd End) : OAuthDecided;

    /// <summary>Another's refresh is under way under consent <paramref name="Generation"/>: nothing is sent until it ends.</summary>
    public sealed record Wait(long Generation) : OAuthDecided;

    /// <summary>A refresh's end with nothing the call can send now: its exchange sent nothing, its token ended, or another's claim holds the grant.</summary>
    public sealed record Released : OAuthDecided;

    /// <summary>The consent the call holds changed (a reconnect, a disconnect): nothing of the call's goes to it.</summary>
    public sealed record Superseded : OAuthDecided;

    /// <summary>No consent to send under: never consented, disconnected, spent or retired.</summary>
    public sealed record Required : OAuthDecided;

    /// <summary>The database's names for the variants, as <c>levee_oauth_verdict</c> declares them.</summary>
    public static readonly IReadOnlyList<string> Labels = ["send", "claimed", "wait", "released", "superseded", "required"];

    public T Match<T>(Func<Send, T> send, Func<Claimed, T> claimed, Func<Wait, T> wait, Func<Released, T> released, Func<Superseded, T> superseded,
        Func<Required, T> required) => this switch
        {
            Send s => send(s),
            Claimed c => claimed(c),
            Wait w => wait(w),
            Released r => released(r),
            Superseded x => superseded(x),
            Required q => required(q),
            _ => throw new UnreachableException($"{GetType().Name} is no store's decision."),
        };
}

/// <summary>A pending generation's access token, sealed under <paramref name="Home"/>.</summary>
internal sealed record OAuthStaged(string Home, byte[] Access);

/// <summary>Whether a token's consent still stands as it's handed to the wire.</summary>
internal enum OAuthHanded
{
    Stands,

    Superseded,

    Required,
}

/// <summary>What a pending consent's confirm did.</summary>
internal enum OAuthConfirmed
{
    Confirmed,

    /// <summary>It no longer waits, or its row changed hands: the consent that stood stands, and it can't be confirmed.</summary>
    Superseded,

    /// <summary>The consent it declared it continues isn't the one standing: nothing written, and it still waits.</summary>
    Discontinued,
}

/// <summary>Whether a consent's tokens were kept, and if not, why.</summary>
internal enum OAuthKept
{
    Kept,

    /// <summary>A newer consent or a disconnect came since: kept nowhere.</summary>
    Superseded,

    /// <summary>Neither attempt's write was answered by the store.</summary>
    Unanswered,

    /// <summary>Neither attempt's tokens could be sealed: the key ring didn't.</summary>
    Unsealed,
}

/// <summary>Where on a send's path the grant store is asked: whether a token may be sent (or what's staged, or what stands), or a token's handoff to the wire.</summary>
internal enum GrantStoreCall
{
    Decision,
    Handoff,
}

/// <summary>
/// A test's faults on the grant store, asked before each call a send makes of it: throws as a store that doesn't answer does
/// (<see cref="TimeoutException"/>) where one is set for <c>scope</c> and the call. Registered by Levee.Testing alone.
/// </summary>
internal interface IGrantStoreFaults
{
    void Before(string scope, GrantStoreCall call);
}

/// <summary>
/// How a claimed refresh is handed to the wire and ended, held from the operation as it's claimed: nothing of the operation's
/// unit or transaction is used after, so a refresh its caller stopped waiting for still ends.
/// </summary>
internal interface IOAuthGrantEnd : IAsyncDisposable
{
    /// <summary>The refresh form's handoff to the wire: its claim the live one, under the consent it was claimed in.</summary>
    Task<OAuthHanded> HandAsync(CancellationToken ct);

    /// <summary>
    /// The claim's end, written once under it (one sent again after its answer was lost applies nothing again); then what may
    /// be sent now: <see cref="OAuthDecided.Send"/>, <see cref="OAuthDecided.Released"/>, <see cref="OAuthDecided.Superseded"/>
    /// or <see cref="OAuthDecided.Required"/>.
    /// </summary>
    Task<OAuthDecided> EndAsync(OAuthEnd end, CancellationToken ct);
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

    /// <summary>The code's digest recorded and a consent's turn taken, in one commit: the turn, or none and why.</summary>
    Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The consent's tokens kept, as generation <paramref name="turn"/>, only while that turn is the one pending: true when
    /// written now, or already (an answer lost); false when a newer consent or a disconnect came since.
    /// </summary>
    Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The consent's tokens kept as turn <paramref name="turn"/>'s pending generation, beside the consent that stands, which goes
    /// on being sent; forgotten <paramref name="lifetime"/> after, by the store's clock. True when kept now, or already (an
    /// answer lost); false when a newer consent or a disconnect came since.
    /// </summary>
    Task<bool> StageConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, TimeSpan lifetime, OperationContext call, CancellationToken ct);

    /// <summary>
    /// Turn <paramref name="turn"/>'s pending generation made the one that stands, in the operation's own transaction: committed,
    /// or rolled back, with its write. Superseded where it's no longer pending (superseded, rejected, disconnected, ended) or
    /// the row no longer names its grant held by <paramref name="key"/>'s holder; where it continues <paramref name="continues"/>,
    /// discontinued, nothing written and the row's lock let go, unless that's the consent standing.
    /// </summary>
    Task<OAuthConfirmed> ConfirmAsync(OAuthGrantKey key, long turn, long? continues, OperationContext call, CancellationToken ct);

    /// <summary>Turn <paramref name="turn"/>'s pending generation forgotten, beside the operation: committed whatever it answers.</summary>
    Task RejectAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct);

    /// <summary>The generation that stands, in the operation's own transaction: 0 for a grant never consented to. Nothing opened.</summary>
    Task<long> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct);

    /// <summary>
    /// Turn <paramref name="turn"/>'s pending access token, while it's pending, live, and its row names its grant held as kept;
    /// null otherwise. Nothing written.
    /// </summary>
    Task<OAuthStaged?> StagedAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct);

    /// <summary>Whether turn <paramref name="turn"/> is still pending as its read is handed to the wire; nothing written.</summary>
    Task<bool> StagedHandAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct);

    /// <summary>
    /// Whether the grant's token may be sent now: <see cref="OAuthDecided.Send"/>, <see cref="OAuthDecided.Claimed"/> (for
    /// <paramref name="lease"/> by the store's clock), <see cref="OAuthDecided.Wait"/>, <see cref="OAuthDecided.Superseded"/> or
    /// <see cref="OAuthDecided.Required"/>. A token is sent only while it lives past <paramref name="skew"/>.
    /// </summary>
    Task<OAuthDecided> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct);

    /// <summary>Whether consent <paramref name="generation"/> still stands as a token of it is handed to the wire; nothing written.</summary>
    Task<OAuthHanded> HandAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct);

    /// <summary>The grant forgotten, in the operation's own transaction: committed, or rolled back, with its write.</summary>
    Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct);

    /// <summary>
    /// A consent begun, in the operation's own transaction: the grant's one attempt waiting for its callback, in place of any
    /// begun before. False where the row's grant was retired.
    /// </summary>
    Task<bool> BeginAttemptAsync(OAuthGrantKey key, OAuthAttempt attempt, OperationContext call, CancellationToken ct);

    /// <summary>The attempt <paramref name="stateDigest"/> names, begun in the call's scope by <paramref name="caller"/> holding the call's holder, and not ended; null where there's none. Nothing consumed.</summary>
    Task<OAuthAttemptFound?> ReadAttemptAsync(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call, CancellationToken ct);

    /// <summary>
    /// Attempt <paramref name="attempt"/> taken, still waiting and the caller's, and its code recorded with a consent's turn, in
    /// one commit beside the operation's, the turn taken to be staged where <paramref name="staged"/>; or why it wasn't taken.
    /// </summary>
    Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, OAuthAttemptCaller caller, byte[] codeDigest, bool staged, OperationContext call,
        CancellationToken ct);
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

/// <summary>A refresh claimed: its refresh token, to hand to the wire once, under the consent it was claimed in, and how it's ended.</summary>
internal sealed record OAuthRefreshClaim(OAuthGrantKey Key, Guid Claim, long Generation, string Home, OAuthToken Refresh, IOAuthGrantEnd End);

/// <summary>
/// The store's decision as a send acts on it, tokens opened: the only source of a grant's token a send carries. Consumed only
/// through <see cref="Match{T}"/>.
/// </summary>
internal abstract record OAuthVerdict
{
    private OAuthVerdict()
    {
    }

    /// <summary>
    /// Send <paramref name="Access"/> now. <paramref name="AccessFor"/> is its life left as the store answered, from
    /// <paramref name="AskedAt"/> (<see cref="TimeProvider.GetTimestamp"/>), so it ages by elapsed time.
    /// </summary>
    public sealed record Send(OAuthToken Access, long Generation, long Issuance, TimeSpan? AccessFor, long AskedAt) : OAuthVerdict;

    /// <summary>The caller's refresh: its refresh token, to hand to the wire once.</summary>
    public sealed record Claimed(OAuthRefreshClaim Claim) : OAuthVerdict;

    /// <summary>The token the store chose, or the caller's claimed refresh token, didn't open: nothing sent, answered as <paramref name="Opened"/>.</summary>
    public sealed record Unopened(SealedOutcome Opened) : OAuthVerdict;

    /// <summary>Another's refresh under consent <paramref name="Generation"/> is under way: asked again once it may have ended.</summary>
    public sealed record Wait(long Generation) : OAuthVerdict;

    /// <summary>A refresh's end with nothing the call can send now.</summary>
    public sealed record Released : OAuthVerdict;

    public sealed record Superseded : OAuthVerdict;

    public sealed record Required : OAuthVerdict;

    /// <summary>The store never answered: nothing proves the consent stands, so nothing is sent.</summary>
    public sealed record Unanswered : OAuthVerdict;

    public T Match<T>(Func<Send, T> send, Func<Claimed, T> claimed, Func<Unopened, T> unopened, Func<Wait, T> wait, Func<Released, T> released,
        Func<Superseded, T> superseded, Func<Required, T> required, Func<Unanswered, T> unanswered) => this switch
        {
            Send s => send(s),
            Claimed c => claimed(c),
            Unopened u => unopened(u),
            Wait w => wait(w),
            Released r => released(r),
            Superseded x => superseded(x),
            Required q => required(q),
            Unanswered n => unanswered(n),
            _ => throw new UnreachableException($"{GetType().Name} is no verdict of the store's."),
        };
}

/// <summary>
/// Connections' OAuth grants as a send has them: every token a send carries had by the store's decision
/// (<see cref="DecideAsync"/>), every handoff of one to the wire checked by it (<see cref="HandsAsync"/>), every refresh ended
/// through it. Tokens are sealed before the ledger is handed them, under purposes binding each to its database, row, home,
/// provider, consent and part, so ciphertext copied anywhere else doesn't open; the scope the operation's, refused for a
/// platform operation (every tenant's) and at a parent's level.
/// </summary>
internal sealed class OAuthGrants(IOAuthGrantLedger ledger, IOAuthGrantSeal seal, TimeProvider time)
{
    public const string Purpose = "Levee.OAuthGrant.v1";

    /// <summary>What a test fails the store with on a send's path (Levee.Testing's <c>GrantStoreFaults</c>); null everywhere else.</summary>
    public IGrantStoreFaults? Faults { get; init; }

    /// <summary>How long one of the grant's writes in a refresh's claim may take: never the caller's, which may stop waiting mid-claim.</summary>
    public static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(15);

    // Disconnected in a unit not yet ended: its row is locked by that unit's own transaction, so a beside read would see the
    // grant as it was, and a beside write would wait on the unit that's waiting on it.
    private static readonly ConditionalWeakTable<object, HashSet<(string Scope, OAuthGrantKey Key)>> Disconnected = [];

    // Confirmed (or asked to be) in a unit not yet ended: its row is held by that unit's own transaction, however the confirm
    // answered, so a beside step of the same unit would wait on the unit that's waiting on it.
    private static readonly ConditionalWeakTable<object, HashSet<(string Scope, OAuthGrantKey Key)>> Confirmed = [];

    /// <summary>The code recorded as spent before it's handed over: the consent's turn, or none and why.</summary>
    public Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, string code, OperationContext call, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (DisconnectedHere(call, Scope(key, call), key))
        {
            throw new InvalidOperationException(OAuthGrantChecks.ConsentAfterDisconnect.Format(call.Descriptor.Name, key.Provider));
        }
        return ledger.BeginConsentAsync(key, SHA256.HashData(Encoding.UTF8.GetBytes(code)), call, ct);
    }

    /// <summary>
    /// A consent begun for <paramref name="key"/>'s grant, in the operation's transaction: its verifier sealed under everything
    /// the attempt is bound to. False where the row's grant was retired.
    /// </summary>
    public Task<bool> BeginAttemptAsync(OAuthGrantKey key, Guid id, byte[] stateDigest, string clientId, string redirectUri, string verifier, DateTimeOffset until,
        OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        var caller = OAuthAttemptCaller.Of(call);
        var plain = Encoding.UTF8.GetBytes(verifier);
        try
        {
            var sealedVerifier = seal.Seal(AttemptPurposes(key, scope, caller, call.Scope.Holder, clientId, redirectUri, id, stateDigest, until), plain);
            return ledger.BeginAttemptAsync(key, new OAuthAttempt(id, stateDigest, caller, clientId, redirectUri, until, sealedVerifier), call, ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// The caller's attempt that <paramref name="state"/> names at <paramref name="provider"/>, and its verifier opened: null where
    /// none waits; a verifier that doesn't open answered as it didn't (the attempt left as it is).
    /// </summary>
    public async Task<(OAuthAttemptFound Found, string? Verifier, SealedOutcome Opened)?> ReadAttemptAsync(string provider, string state, OperationContext call, CancellationToken ct)
    {
        Scope(provider, call);
        var caller = OAuthAttemptCaller.Of(call);
        var digest = StateDigest(state);
        if (await ledger.ReadAttemptAsync(provider, digest, caller, call, ct) is not { } found)
        {
            return null;
        }
        var key = OAuthGrantKey.Of(provider, found.Row, found.RowHolder);
        byte[]? plain = null;
        try
        {
            plain = seal.Open(AttemptPurposes(key, call.Scope.Key ?? "", caller, call.Scope.Holder, found.ClientId, found.RedirectUri, found.Id, digest, found.Until), found.Verifier);
            return (found, Encoding.UTF8.GetString(plain), SealedOutcome.Opened);
        }
        catch (CryptographicException e)
        {
            return (found, null, SealedOpen.Unreachable(e) ? SealedOutcome.Unreachable : SealedOutcome.Unreadable);
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    /// <summary>The caller's attempt taken and its code recorded spent with a consent's turn, in one commit; or why it wasn't taken.</summary>
    public Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, string code, bool staged, OperationContext call, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (DisconnectedHere(call, Scope(key, call), key))
        {
            throw new InvalidOperationException(OAuthGrantChecks.ConsentAfterDisconnect.Format(call.Descriptor.Name, key.Provider));
        }
        return ledger.FinishAttemptAsync(key, attempt, OAuthAttemptCaller.Of(call), SHA256.HashData(Encoding.UTF8.GetBytes(code)), staged, call, ct);
    }

    /// <summary>A state as the ledger keeps it: its digest, so what's kept can't be sent back as a callback.</summary>
    public static byte[] StateDigest(string state) => SHA256.HashData(Encoding.UTF8.GetBytes(state));

    /// <summary>
    /// The consent's tokens kept as its turn's generation, or why not: a newer consent or a disconnect came since, or neither
    /// attempt reached the store, or sealed its tokens.
    /// </summary>
    public Task<OAuthKept> EndConsentAsync(OAuthGrantKey key, OAuthConsentTurn turn, OAuthIssued issued, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(issued);
        var scope = Scope(key, call);
        return KeptAsync(call, scope, key, () => Sealed(key, turn.Home, turn.Turn, issued), (tokens, store) => ledger.EndConsentAsync(key, turn.Turn, tokens, call, store));
    }

    /// <summary>
    /// The consent's tokens kept as its turn's pending generation, beside the one that stands, until <paramref name="lifetime"/>
    /// has passed, or why not, as <see cref="EndConsentAsync"/> answers.
    /// </summary>
    public Task<OAuthKept> StageConsentAsync(OAuthGrantKey key, OAuthConsentTurn turn, OAuthIssued issued, TimeSpan lifetime, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(issued);
        var scope = Scope(key, call);
        return KeptAsync(call, scope, key, () => Sealed(key, turn.Home, turn.Turn, issued),
            (tokens, store) => ledger.StageConsentAsync(key, turn.Turn, tokens, lifetime, call, store));
    }

    /// <summary>
    /// A consent's tokens sealed and written as <see cref="KeepAsync{T}"/> writes them, each attempt sealing again: what neither
    /// attempt kept told apart by whether its last failed sealing (the key ring's) or writing (the store's).
    /// </summary>
    private static async Task<OAuthKept> KeptAsync(OperationContext call, string scope, OAuthGrantKey key, Func<OAuthSealedTokens> sealing,
        Func<OAuthSealedTokens, CancellationToken, Task<bool>> write)
    {
        var unsealed = false;
        var kept = await KeepAsync<bool?>(call, scope, key, false, null, async store =>
        {
            OAuthSealedTokens tokens;
            try
            {
                tokens = sealing();
                unsealed = false;
            }
            catch (CryptographicException)
            {
                unsealed = true;
                throw;
            }
            return await write(tokens, store);
        });
        return kept switch
        {
            true => OAuthKept.Kept,
            false => OAuthKept.Superseded,
            null => unsealed ? OAuthKept.Unsealed : OAuthKept.Unanswered,
        };
    }

    /// <summary>
    /// <paramref name="pending"/> made the consent that stands, in the operation's own transaction: superseded where it no longer
    /// waits (superseded, rejected, disconnected, ended) or its row changed hands; discontinued where it continues
    /// <paramref name="continues"/> and that isn't the consent standing.
    /// </summary>
    public async Task<OAuthConfirmed> ConfirmAsync(PendingConsent pending, long? continues, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(pending.Key, call);
        if (DisconnectedHere(call, scope, pending.Key))
        {
            return OAuthConfirmed.Superseded;
        }
        var marked = Remember(Confirmed, call, scope, pending.Key);
        var confirmed = await ledger.ConfirmAsync(pending.Key, pending.Turn, continues, call, ct);
        // Nothing of this call holds the row now: a step after it is the unit's as before, unless an earlier confirm holds it.
        if (confirmed == OAuthConfirmed.Discontinued && marked)
        {
            Forget(Confirmed, call, scope, pending.Key);
        }
        return confirmed;
    }

    /// <summary><paramref name="pending"/> forgotten beside the operation, committed whatever it answers; nothing where this unit disconnected it.</summary>
    public Task RejectAsync(PendingConsent pending, OperationContext call)
    {
        var scope = Scope(pending.Key, call);
        HeldHere(call, scope, pending.Key, "reject");
        return DisconnectedHere(call, scope, pending.Key)
            ? Task.CompletedTask
            : KeepAsync(call, scope, pending.Key, true, false, async store =>
            {
                await ledger.RejectAsync(pending.Key, pending.Turn, call, store);
                return true;
            });
    }

    /// <summary>The generation that stands, as the operation's own transaction reads it.</summary>
    public async Task<ConsentGeneration> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        Faults?.Before(scope, GrantStoreCall.Decision);
        return ConsentGeneration.Of(key, await ledger.GenerationAsync(key, call, ct));
    }

    /// <summary>
    /// <paramref name="pending"/>'s access token, opened, while it waits: none where it no longer does (or this unit disconnected
    /// it), or answered as it didn't open.
    /// </summary>
    public async Task<(OAuthToken? Access, SealedOutcome Opened)> StagedAsync(PendingConsent pending, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(pending.Key, call);
        HeldHere(call, scope, pending.Key, "read who consented");
        if (DisconnectedHere(call, scope, pending.Key))
        {
            return (null, SealedOutcome.Opened);
        }
        Faults?.Before(scope, GrantStoreCall.Decision);
        if (await ledger.StagedAsync(pending.Key, pending.Turn, call, ct) is not { } staged)
        {
            return (null, SealedOutcome.Opened);
        }
        var (access, opened) = Open(pending.Key, staged.Home, pending.Turn, Part.Access, staged.Access);
        return (access, access is null && opened == SealedOutcome.Opened ? SealedOutcome.Unreadable : opened);
    }

    /// <summary>Whether <paramref name="pending"/> still waits as its read is handed to the wire.</summary>
    public Task<bool> StagedHandsAsync(PendingConsent pending, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(pending.Key, call);
        if (DisconnectedHere(call, scope, pending.Key))
        {
            return Task.FromResult(false);
        }
        Faults?.Before(scope, GrantStoreCall.Handoff);
        return ledger.StagedHandAsync(pending.Key, pending.Turn, call, ct);
    }

    /// <summary>
    /// Whether the grant's token may be sent now, and what: the one way a send has one. A unit's own disconnect answers as the
    /// store would, since its transaction holds the row: a call holding no consent finds none, one holding one finds it superseded.
    /// </summary>
    public async Task<OAuthVerdict> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var scope = Scope(key, call);
        if (DisconnectedHere(call, scope, key))
        {
            return ask is OAuthAsk.Fresh ? new OAuthVerdict.Required() : new OAuthVerdict.Superseded();
        }
        HeldHere(call, scope, key, "send");
        var at = time.GetTimestamp();
        Faults?.Before(scope, GrantStoreCall.Decision);
        var decided = await ledger.DecideAsync(key, ask, lease, skew, call, ct);
        return await decided.Match<Task<OAuthVerdict>>(
            send: s => Task.FromResult(Sent(key, s, at)),
            claimed: async c =>
            {
                var (refresh, opened) = Open(key, c.Home, c.Generation, Part.Refresh, c.Refresh);
                if (refresh is not null)
                {
                    return new OAuthVerdict.Claimed(new OAuthRefreshClaim(key, c.Claim, c.Generation, c.Home, refresh,
                        Faults is { } faults ? new FaultedEnd(c.End, faults, scope) : c.End));
                }
                // Never handed to the wire, so not spent: the next claim's, once its ring reaches the key.
                await using (c.End)
                {
                    using var store = new CancellationTokenSource(StoreTimeout);
                    await c.End.EndAsync(new OAuthEnd.Unsent(), store.Token);
                }
                return new OAuthVerdict.Unopened(opened == SealedOutcome.Opened ? SealedOutcome.Unreadable : opened);
            },
            wait: w => Task.FromResult<OAuthVerdict>(new OAuthVerdict.Wait(w.Generation)),
            released: _ => throw Unanswerable(key, "released", "a send's decision"),
            superseded: _ => Task.FromResult<OAuthVerdict>(new OAuthVerdict.Superseded()),
            required: _ => Task.FromResult<OAuthVerdict>(new OAuthVerdict.Required()));
    }

    /// <summary>Whether consent <paramref name="generation"/> still stands as a token of it is handed to the wire.</summary>
    public Task<OAuthHanded> HandsAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        if (DisconnectedHere(call, scope, key))
        {
            return Task.FromResult(OAuthHanded.Superseded);
        }
        HeldHere(call, scope, key, "send");
        Faults?.Before(scope, GrantStoreCall.Handoff);
        return ledger.HandAsync(key, generation, call, ct);
    }

    /// <summary>A claim's end whose handoff a test fails as the store would; its end itself passes, so no claim is left unended.</summary>
    private sealed class FaultedEnd(IOAuthGrantEnd end, IGrantStoreFaults faults, string scope) : IOAuthGrantEnd
    {
        public Task<OAuthHanded> HandAsync(CancellationToken ct)
        {
            faults.Before(scope, GrantStoreCall.Handoff);
            return end.HandAsync(ct);
        }

        public Task<OAuthDecided> EndAsync(OAuthEnd ended, CancellationToken ct) => end.EndAsync(ended, ct);

        public ValueTask DisposeAsync() => end.DisposeAsync();
    }

    /// <summary>A claimed refresh the vendor answered tokens to, ended: then what may be sent now.</summary>
    public Task<OAuthVerdict> RefreshedAsync(OAuthRefreshClaim claim, OAuthIssued issued, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(issued);
        return EndAsync(claim, new OAuthEnd.Refreshed(Sealed(claim.Key, claim.Home, claim.Generation, issued)), call);
    }

    /// <summary>A claimed refresh that reached no vendor, or whose client the wire refused: its refresh token the next claim's.</summary>
    public Task<OAuthVerdict> UnsentAsync(OAuthRefreshClaim claim, OperationContext call) => EndAsync(claim, new OAuthEnd.Unsent(), call);

    /// <summary>A claimed refresh that may have reached the vendor with no answer that could be kept: never sent again.</summary>
    public Task<OAuthVerdict> SpentAsync(OAuthRefreshClaim claim, OperationContext call) => EndAsync(claim, new OAuthEnd.Spent(), call);

    /// <summary>
    /// Whether <paramref name="unit"/> disconnected <paramref name="row"/>'s grant at every one of <paramref name="providers"/>:
    /// the row and the grant both, since one grant value may have been given to two rows.
    /// </summary>
    public static bool DisconnectedIn(object unit, OAuthConnectionRow row, IReadOnlyList<string> providers)
    {
        if (!Disconnected.TryGetValue(unit, out var keys))
        {
            return providers.Count == 0;
        }
        lock (keys)
        {
            return providers.All(p => keys.Any(k => k.Key.Row == row && k.Key.Provider == p));
        }
    }

    public async Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var scope = Scope(key, call);
        await ledger.DisconnectAsync(key, call, ct);
        Remember(Disconnected, call, scope, key);
    }

    private static bool Remember(ConditionalWeakTable<object, HashSet<(string Scope, OAuthGrantKey Key)>> table, OperationContext call, string scope, OAuthGrantKey key)
    {
        var keys = table.GetOrCreateValue(call.Unit!);
        lock (keys)
        {
            return keys.Add((scope, key));
        }
    }

    private static void Forget(ConditionalWeakTable<object, HashSet<(string Scope, OAuthGrantKey Key)>> table, OperationContext call, string scope, OAuthGrantKey key)
    {
        if (table.TryGetValue(call.Unit!, out var keys))
        {
            lock (keys)
            {
                keys.Remove((scope, key));
            }
        }
    }

    /// <summary>Refuses a beside step on a grant this unit's own transaction holds by its confirm.</summary>
    private static void HeldHere(OperationContext call, string scope, OAuthGrantKey key, string step)
    {
        if (call.Unit is { } unit && Confirmed.TryGetValue(unit, out var keys))
        {
            lock (keys)
            {
                if (keys.Contains((scope, key)))
                {
                    throw new InvalidOperationException(OAuthGrantChecks.AfterConfirm.Format(call.Descriptor.Name, key.Provider, step));
                }
            }
        }
    }

    /// <summary>
    /// A claim's end, written on no caller's time, and then what may be sent; never one this unit disconnected, whose row its own
    /// transaction holds. Unanswered, never a guess, where neither try reached the store.
    /// </summary>
    private async Task<OAuthVerdict> EndAsync(OAuthRefreshClaim claim, OAuthEnd end, OperationContext call)
    {
        var at = time.GetTimestamp();
        var scope = Scope(claim.Key, call);
        var decided = await KeepAsync<OAuthDecided?>(call, scope, claim.Key, new OAuthDecided.Superseded(), null, async store => await claim.End.EndAsync(end, store));
        if (decided is null)
        {
            return new OAuthVerdict.Unanswered();
        }
        return decided.Match<OAuthVerdict>(
            send: s => Sent(claim.Key, s, at),
            claimed: _ => throw Unanswerable(claim.Key, "claimed", "a refresh's end"),
            wait: _ => throw Unanswerable(claim.Key, "wait", "a refresh's end"),
            released: _ => new OAuthVerdict.Released(),
            superseded: _ => new OAuthVerdict.Superseded(),
            required: _ => new OAuthVerdict.Required());
    }

    private OAuthVerdict Sent(OAuthGrantKey key, OAuthDecided.Send send, long at)
    {
        var (access, opened) = Open(key, send.Home, send.Generation, Part.Access, send.Access);
        return access is null
            ? new OAuthVerdict.Unopened(opened == SealedOutcome.Opened ? SealedOutcome.Unreadable : opened)
            : new OAuthVerdict.Send(access, send.Generation, send.Issuance, send.AccessFor, at);
    }

    private static InvalidOperationException Unanswerable(OAuthGrantKey key, string verdict, string asked) =>
        new($"{key}'s grant store answered {verdict} to {asked}, which it never answers so.");

    /// <summary>
    /// A write after the vendor answered, sealed again on each attempt so what's left of the token's lifetime is what's kept;
    /// tried once more when it throws, since a first that failed before its commit wrote nothing, and one whose commit's
    /// answer was lost is acknowledged by the second without being applied again. <paramref name="changed"/> where this unit
    /// disconnected the grant, <paramref name="unkept"/> where neither write answered.
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Whatever the first write threw, the second under the same fence decides.")]
    private static async Task<T> KeepAsync<T>(OperationContext call, string scope, OAuthGrantKey key, T changed, T unkept, Func<CancellationToken, Task<T>> write)
    {
        if (DisconnectedHere(call, scope, key))
        {
            return changed;
        }
        try
        {
            using var first = new CancellationTokenSource(StoreTimeout);
            return await write(first.Token);
        }
        catch (Exception)
        {
            // Disconnected meanwhile, by the same unit: its row is locked by that unit's transaction.
            if (DisconnectedHere(call, scope, key))
            {
                return changed;
            }
            try
            {
                using var second = new CancellationTokenSource(StoreTimeout);
                return await write(second.Token);
            }
            catch (Exception)
            {
                return unkept;
            }
        }
    }

    private OAuthSealedTokens Sealed(OAuthGrantKey key, string home, long generation, OAuthIssued issued)
    {
        TimeSpan? Left() => issued.Lifetime is { } lifetime ? lifetime - time.GetElapsedTime(issued.AnsweredAt) : null;
        // Ended while its write was recovered: kept as none, so the next send refreshes rather than send one that's ended.
        var access = Left() is { } left && left <= TimeSpan.Zero ? null : Seal(key, home, generation, Part.Access, issued.Access);
        return new OAuthSealedTokens(access, Left, issued.Refresh is { } refresh ? Seal(key, home, generation, Part.Refresh, refresh) : null);
    }

    private byte[] Seal(OAuthGrantKey key, string home, long generation, Part part, OAuthToken token)
    {
        var plain = Encoding.UTF8.GetBytes(token.Value);
        try
        {
            return seal.Seal(Purposes(key, home, generation, part), plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private (OAuthToken? Token, SealedOutcome Opened) Open(OAuthGrantKey key, string home, long generation, Part part, byte[] ciphertext)
    {
        byte[]? plain = null;
        try
        {
            plain = seal.Open(Purposes(key, home, generation, part), ciphertext);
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

    // Each its own purpose, never joined: a schema or a home with a separator in it would otherwise name another's.
    internal static string[] Purposes(OAuthGrantKey key, string home, long generation, Part part) =>
    [
        Purpose, key.Row.Database, key.Row.Schema, key.Row.Table, key.Row.Key.ToString("D"), key.Row.Grant.ToString("D"), home, key.Provider,
        generation.ToString(System.Globalization.CultureInfo.InvariantCulture), part == Part.Access ? "access" : "refresh",
        // A held row's grant is its holder's: a grant on a row with none keeps the purposes it had before holders.
        .. key.Holder is { } holder ? new[] { $"holder:{holder}" } : [],
    ];

    public const string AttemptPurpose = "Levee.OAuthAttempt.v1";

    // An attempt's verifier opens only for the attempt as it was begun: its row and the row's holder, its scope, who began it
    // holding which holder (or consenting for it, in which sign-in, under which access word), and with which client and redirect
    // URI, so a row of the attempt edited in place opens nothing. An ordinary attempt's are as they were before holders consented.
    internal static string[] AttemptPurposes(OAuthGrantKey key, string scope, OAuthAttemptCaller caller, string? callerHolder, string clientId, string redirectUri, Guid attempt,
        byte[] stateDigest, DateTimeOffset until) =>
    [
        AttemptPurpose, key.Row.Database, key.Row.Schema, key.Row.Table, key.Row.Key.ToString("D"), key.Row.Grant.ToString("D"), scope, key.Provider, caller.Subject,
        clientId, redirectUri, attempt.ToString("D"), Convert.ToHexString(stateDigest),
        (until.UtcTicks / 10).ToString(System.Globalization.CultureInfo.InvariantCulture),
        .. key.Holder is { } holder ? new[] { $"holder:{holder}" } : [],
        .. caller.Consenting ? new[] { "consenting", $"session:{caller.Session}", $"access:{caller.Access}" }
            : callerHolder is { } held ? new[] { $"caller-holder:{held}" } : [],
    ];

    internal enum Part
    {
        Access,
        Refresh,
    }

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

    /// <summary>The scope the operation runs in: its whole key, <c>""</c> for an unscoped one's.</summary>
    private static string Scope(OAuthGrantKey key, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Scope(key.Provider, call);
    }

    private static string Scope(string provider, OperationContext call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var name = call.Descriptor.Name;
        if (call.Scope.Parent is not null)
        {
            throw new InvalidOperationException(OAuthGrantChecks.AtParentLevel.Format(name, provider));
        }
        if (call.Scope.Platform)
        {
            throw new InvalidOperationException(OAuthGrantChecks.Platform.Format(name, provider));
        }
        if (call.Unit is null)
        {
            throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(name, provider));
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

    public static readonly RunTimeCheck ContinueUninstalled = new(Area,
        "{0} confirmed {1}'s pending consent as continuing the one it replaces, and Levee's schema in {2} has no such confirm yet (0.22's "
        + "migration hasn't run): nothing was confirmed. Fix: as the schema's owner, add a new migration (dotnet ef migrations add Levee022) whose "
        + "Up is migrationBuilder.UpgradeLeveeSchema({3}), then run the Tool; until then, ConfirmAsync(pending, ct).");

    public static readonly RunTimeCheck NoUnit = new(Area,
        "{0} reached {1}'s OAuth grant for a connection from where no unit of work keeps it (a subscription's). Fix: send it from an "
        + "operation's handler, declared Effects.External.");

    public static readonly RunTimeCheck ConsentAfterDisconnect = new(Area,
        "{0} took a consent for {1}'s OAuth grant for a connection after disconnecting it in the same operation, whose transaction holds "
        + "the grant until it ends. Fix: take the consent in an operation of its own, the callback's, once the disconnect has committed.");

    public static readonly RunTimeCheck AfterConfirm = new(Area,
        "{0} asked to {2} with {1}'s OAuth grant for a connection after confirming a consent of it in the same operation, whose transaction "
        + "holds the grant until it ends. Fix: confirm last, after the consent's read of who consented, and send from an operation of its own once "
        + "the confirm has committed: a job the confirming write enqueues, await <yourJobs>.EnqueueAsync(new <YourSend>(<yourConnection>.Id), ct), "
        + "or, for a person's consent for a holder, which enqueues nothing of the holder's, the holder's own next call.");

    public static readonly StartupCheck GrantTwice = new(Area,
        "{0} keeps two OAuth grants, {1} and {2}, and a row's grant at a provider is one. Fix: one OAuthGrant on the connection, "
        + "public OAuthGrant Grant {{ get; private set; }}, consented to once for each provider that sends with it.");

    public static readonly RunTimeCheck GrantHolderChanged = new(Area,
        "{0}.{1}, an OAuth grant, was saved with its row given another holder ({2}), and its tokens are sealed under the holder that consented, "
        + "so they'd open for no one. Fix: disconnect it in the same operation first, await <yourAuthorizationCode>.DisconnectAsync(<yourConnection>.Grant, ct), "
        + "give the row its holder, and have that holder consent again.");

    public static readonly RunTimeCheck GrantLeftConnected = new(Area,
        "{0}.{1}, an OAuth grant, was {2} without being disconnected, so a node that loaded the connection before would still send "
        + "with its consent. Fix: disconnect it in the same operation first, await <yourAuthorizationCode>.DisconnectAsync(<yourConnection>.Grant, ct), "
        + "through the adapter's port.");

    public static readonly RunTimeCheck GrantBeforeSaved = new(Area,
        "{0} {1} was handed {2}'s OAuth grant before it was saved, so no row names it yet. Fix: make the connection in an operation of its "
        + "own (the consent's start), and consent and send from the operations that load it after it commits.");

    public static readonly RunTimeCheck GrantOutsideItsOperation = new(Area,
        "{0} {1} was handed the OAuth grant of {2} outside the operation that loaded it. Fix: load the connection in the operation that "
        + "sends, and hand its Grant down the port as it is.");

    public static readonly RunTimeCheck GrantWhereItWasMade = new(Area,
        "{0} {1} was handed the OAuth grant of {2} in the operation that made it, which may still roll back. Fix: consent and send from an "
        + "operation that loads the connection after this one commits.");

    public static readonly RunTimeCheck GrantOnUnisolatedRoot = new(Area,
        "{0} reached {1}'s OAuth grant on {2}, whose table isn't isolated by scope or by partition, and a user's consent is kept on a row "
        + "one scope, or one partition, owns and writes: a partition's read-only table (EnableScopePartitionReadOnly) is the platform's to write, so it keeps none. "
        + "Fix: keep the connection on a root isolated by EnableScopeIsolation or EnableScopePartitionIsolation.");

    public static readonly RunTimeCheck GrantKeptElsewhere = new(Area,
        "{0} reached {1}'s OAuth grant on {2} from scope '{3}', and the grant is kept under the scope its row was first consented in, spelled "
        + "another way. Fix: name the operation's scope as the row's owner column holds it.");

    public static readonly StartupCheck NoStore = new(Area,
        "{0} by each connection's OAuth grant, and no store of Levee's keeps grants between nodes here. Fix: compose the app's database "
        + "with AddLeveePostgres<YourDbContext>() in every Host that sends to {1}.");

    public static readonly StartupCheck NotDurable = new(Area,
        "{0} by each connection's OAuth grant, kept here in a store that a restart loses (one in memory, a test's), and a rotated refresh "
        + "token lost is a grant lost. Fix: compose the app's database with AddLeveePostgres<YourDbContext>(); keep the in-memory store to tests.");
}

/// <summary>A Host whose providers authenticate by connections' grants has a ledger that keeps them between nodes, and across restarts.</summary>
internal sealed class OAuthGrantStoreAtStart : ILeveeStartCheck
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

/// <summary>What a person's consent for a holder (<see cref="Holders.Consent"/>) refuses: anything of the holder's but its grant's consent.</summary>
internal static class HolderConsentChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck ConsentingSends = new(Area,
        "{0} consents for {2} (Holders = Holders.Consent), and sent {1} from its handler: a person consenting for a holder begins and finishes that holder's "
        + "grant's consent alone, and sends, enqueues, starts and opens nothing as the holder's. Fix: send {1} from an operation of its own, by its own caller, once the consent has committed.");

    public static readonly RunTimeCheck ConsentSent = new(Area,
        "{0} sent {1}, a person's consent for a holder (Holders = Holders.Consent), from its handler: a holder's consent is sent by the signed-in person alone, "
        + "from the browser's begin and its callback. Fix: map it with MapLeveeConsent, and send nothing else to it.");

    public static readonly RunTimeCheck ConsentingUses = new(Area,
        "{0} consents for {1} (Holders = Holders.Consent), and asked to {2}: a person consenting for a holder begins and finishes that holder's grant's consent "
        + "alone, and uses nothing of the holder's. Fix: {2} from an operation the holder itself calls (its caller an IHeldPrincipal), or one that manages every holder's (Holders = Holders.Any).");
}
