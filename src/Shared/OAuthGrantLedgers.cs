using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// Connections' OAuth grants kept in memory, for tests: decided, claimed, fenced and spent as the database's are, by the clock
/// of its own, and not durable, so a Host that keeps grants doesn't start on it. It has no tables, so a grant's home is the
/// scope of the operation that first kept it, and another scope's ask of it is refused. Shared by two compositions, it's two
/// nodes' one store.
/// </summary>
internal sealed class OAuthGrantsInMemory(TimeProvider time) : IOAuthGrantLedger
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Provider, string Connection), Row> _grants = [];
    private readonly HashSet<(string Provider, string Digest)> _codes = [];
    private readonly Dictionary<(string Provider, string Connection), Begun> _attempts = [];

    public bool Durable => false;

    public Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct) =>
        Task.FromResult(Turn(key, codeDigest, staged: false, call));

    private OAuthConsentBegun Turn(OAuthGrantKey key, byte[] codeDigest, bool staged, OperationContext call)
    {
        lock (_lock)
        {
            if (!_codes.Add((key.Provider, Convert.ToHexString(codeDigest))))
            {
                return new OAuthConsentBegun.Delivered();
            }
            var row = Kept(key, call);
            row.Consent++;
            row.Pending = row.Consent;
            row.PendingStaged = staged;
            // A newer turn supersedes a consent still waiting for the app's decision.
            Unstage(row);
            return new OAuthConsentBegun.Taken(new OAuthConsentTurn(row.Consent, Home(call)));
        }
    }

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct)
    {
        var arrived = time.GetUtcNow();
        lock (_lock)
        {
            if (Find(key, call) is not { } row)
            {
                return Task.FromResult(false);
            }
            if (row.Pending != turn)
            {
                return Task.FromResult(row.Generation == turn);
            }
            if (row.PendingStaged)
            {
                return Task.FromResult(false);
            }
            row.Generation = turn;
            row.Pending = null;
            row.Issuance++;
            row.State = "connected";
            (row.Access, row.AccessUntil, row.Refresh) = (Copy(tokens.Access), Until(tokens, arrived), Copy(tokens.Refresh));
            (row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, null);
            return Task.FromResult(true);
        }
    }

    public Task<bool> StageConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, TimeSpan lifetime, OperationContext call, CancellationToken ct)
    {
        var arrived = time.GetUtcNow();
        lock (_lock)
        {
            if (Find(key, call) is not { } row)
            {
                return Task.FromResult(false);
            }
            if (row.Pending != turn)
            {
                return Task.FromResult(row.Staged == turn);
            }
            if (!row.PendingStaged)
            {
                return Task.FromResult(false);
            }
            (row.Pending, row.PendingStaged) = (null, false);
            row.Staged = turn;
            (row.StagedAccess, row.StagedAccessUntil, row.StagedRefresh, row.StagedUntil) = (Copy(tokens.Access), Until(tokens, arrived), Copy(tokens.Refresh), arrived + lifetime);
            return Task.FromResult(true);
        }
    }

    public Task<OAuthConfirmed> ConfirmAsync(OAuthGrantKey key, long turn, long? continues, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (Find(key, call) is not { } row || row.Staged != turn || row.StagedUntil <= now)
            {
                return Task.FromResult(OAuthConfirmed.Superseded);
            }
            if (continues is { } replaced && (row.Generation != replaced || row.Generation == 0 || row.State == "none"))
            {
                return Task.FromResult(OAuthConfirmed.Discontinued);
            }
            row.Generation = turn;
            row.Issuance++;
            row.State = "connected";
            (row.Access, row.AccessUntil, row.Refresh) = (row.StagedAccess, row.StagedAccessUntil, row.StagedRefresh);
            (row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, null);
            Unstage(row);
            return Task.FromResult(OAuthConfirmed.Confirmed);
        }
    }

    public Task RejectAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            if (Find(key, call) is { } row && row.Staged == turn)
            {
                Unstage(row);
            }
        }
        return Task.CompletedTask;
    }

    public Task<long> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(Find(key, call)?.Generation ?? 0);
        }
    }

    public Task<OAuthStaged?> StagedAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            return Task.FromResult(Find(key, call) is { } row && row.Staged == turn && row.StagedUntil > now && row.StagedAccess is { } access
                && (row.StagedAccessUntil is not { } until || until > now)
                ? new OAuthStaged(Home(call), Copy(access)!)
                : null);
        }
    }

    public Task<bool> StagedHandAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(Find(key, call) is { } row && row.Staged == turn && row.StagedUntil > time.GetUtcNow());
        }
    }

    private static void Unstage(Row row) =>
        (row.Staged, row.StagedAccess, row.StagedAccessUntil, row.StagedRefresh, row.StagedUntil) = (null, null, null, null, null);

    public Task<OAuthDecided> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct)
    {
        var (generation, refused) = ask switch
        {
            OAuthAsk.Fresh => ((long?)null, (long?)null),
            OAuthAsk.Held held => (held.Generation, held.Refused),
            _ => throw new System.Diagnostics.UnreachableException($"{ask} is no ask of a send's."),
        };
        var home = Home(call);
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var row = Find(key, call);
            if (generation is { } held && (row?.Generation ?? 0) != held)
            {
                return Decided(new OAuthDecided.Superseded());
            }
            if (row is null)
            {
                return Decided(new OAuthDecided.Required());
            }
            Lapse(row, now);
            switch (row.State)
            {
                case "none" or "spent":
                    return Decided(new OAuthDecided.Required());
                case "refreshing":
                    return Decided(new OAuthDecided.Wait(row.Generation));
            }
            if (row.Access is not null && (refused is null || row.Issuance != refused)
                && (row.AccessUntil is not { } until || until - now > (row.Refresh is null ? TimeSpan.Zero : skew)))
            {
                return Decided(new OAuthDecided.Send(home, row.Generation, row.Issuance, Copy(row.Access)!, row.AccessUntil - now));
            }
            if (row.Refresh is not null)
            {
                row.State = "refreshing";
                (row.Claim, row.ClaimedUntil, row.EndedClaim) = (Guid.NewGuid(), now + lease, null);
                return Decided(new OAuthDecided.Claimed(home, row.Generation, row.Claim.Value, Copy(row.Refresh)!, new End(this, key, call, row.Claim.Value, row.Generation)));
            }
            // Nothing renews it, and it's ended or refused: retired on every node.
            row.State = "spent";
            (row.Access, row.AccessUntil) = (null, null);
            return Decided(new OAuthDecided.Required());
        }
    }

    public Task<OAuthHanded> HandAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct) =>
        Task.FromResult(Handed(key, call, generation, claim: null));

    public Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var row = Kept(key, call);
            row.Consent++;
            row.Generation = row.Consent;
            (row.Pending, row.PendingStaged) = (null, false);
            row.State = "none";
            (row.Access, row.AccessUntil, row.Refresh, row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, null, null, null, null);
            Unstage(row);
        }
        return Task.CompletedTask;
    }

    public Task<bool> BeginAttemptAsync(OAuthGrantKey key, OAuthAttempt attempt, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var consent = Find(key, call)?.Consent ?? 0;
            _attempts[(key.Provider, key.Connection)] = new Begun(key, attempt with { StateDigest = Copy(attempt.StateDigest)!, Verifier = Copy(attempt.Verifier)! },
                Home(call), call.Scope.Holder ?? "", consent);
            return Task.FromResult(true);
        }
    }

    public Task<OAuthAttemptFound?> ReadAttemptAsync(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var waiting = Waiting(provider, stateDigest, caller, call);
            return Task.FromResult(waiting is null ? null
                : new OAuthAttemptFound(waiting.Key.Row, waiting.Key.Holder, waiting.Attempt.Id, waiting.Attempt.ClientId, waiting.Attempt.RedirectUri,
                    Copy(waiting.Attempt.Verifier)!, waiting.Attempt.Until));
        }
    }

    public async Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, OAuthAttemptCaller caller, byte[] codeDigest, bool staged,
        OperationContext call, CancellationToken ct)
    {
        if (caller.Consenting && !staged)
        {
            throw new ArgumentException("A consent for a holder is finished pending the app's decision.", nameof(staged));
        }
        lock (_lock)
        {
            if (!_attempts.TryGetValue((key.Provider, key.Connection), out var waiting) || waiting.Attempt.Id != attempt.Id || waiting.Attempt.Until != attempt.Until
                || Waiting(key.Provider, waiting.Attempt.StateDigest, caller, call) != waiting || (Find(key, call)?.Consent ?? 0) != waiting.Consent)
            {
                return new OAuthAttemptFinished.Gone();
            }
            _attempts.Remove((key.Provider, key.Connection));
        }
        return new OAuthAttemptFinished.Taken(Turn(key, codeDigest, staged, call));
    }

    /// <summary>The attempt <paramref name="stateDigest"/> names, as <paramref name="caller"/> may finish it in the call's scope and holder, and not ended.</summary>
    private Begun? Waiting(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call) =>
        _attempts.Values.FirstOrDefault(w => w.Key.Provider == provider && w.Attempt.StateDigest.AsSpan().SequenceEqual(stateDigest) && w.Attempt.Caller == caller
            && w.Scope == Home(call) && w.Holder == (call.Scope.Holder ?? "") && w.Attempt.Until > time.GetUtcNow());

    private sealed record Begun(OAuthGrantKey Key, OAuthAttempt Attempt, string Scope, string Holder, long Consent);

    private OAuthHanded Handed(OAuthGrantKey key, OperationContext call, long generation, Guid? claim)
    {
        lock (_lock)
        {
            if (Find(key, call) is not { } row || row.Generation != generation)
            {
                return OAuthHanded.Superseded;
            }
            Lapse(row, time.GetUtcNow());
            return row.State is "none" or "spent" || (claim is not null && (row.State != "refreshing" || row.Claim != claim)) ? OAuthHanded.Required : OAuthHanded.Stands;
        }
    }

    private OAuthDecided Ended(OAuthGrantKey key, OperationContext call, Guid claim, long generation, OAuthEnd end)
    {
        var arrived = time.GetUtcNow();
        var home = Home(call);
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (Find(key, call) is not { } row || row.Generation != generation)
            {
                return new OAuthDecided.Superseded();
            }
            Lapse(row, now);
            if (row.EndedClaim != claim && row.Claim == claim && row.State == "refreshing")
            {
                switch (end)
                {
                    case OAuthEnd.Refreshed { Tokens: var tokens }:
                        row.State = "connected";
                        row.Issuance++;
                        (row.Access, row.AccessUntil) = (Copy(tokens.Access), Until(tokens, arrived));
                        row.Refresh = Copy(tokens.Refresh) ?? row.Refresh;
                        break;
                    case OAuthEnd.Unsent:
                        row.State = "connected";
                        break;
                    default:
                        row.State = "spent";
                        (row.Access, row.AccessUntil, row.Refresh) = (null, null, null);
                        break;
                }
                (row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, claim);
            }
            if (end is OAuthEnd.Spent || row.State is "none" or "spent")
            {
                return new OAuthDecided.Required();
            }
            if (end is OAuthEnd.Unsent || row.State != "connected" || row.Access is null || row.AccessUntil <= now)
            {
                return new OAuthDecided.Released();
            }
            return new OAuthDecided.Send(home, row.Generation, row.Issuance, Copy(row.Access)!, row.AccessUntil - now);
        }
    }

    private static Task<OAuthDecided> Decided(OAuthDecided decided) => Task.FromResult(decided);

    /// <summary>A claim whose lease ran out may have had its refresh token reach the vendor: forgotten, never handed out again.</summary>
    private static void Lapse(Row row, DateTimeOffset now)
    {
        if (row.State == "refreshing" && row.ClaimedUntil <= now)
        {
            row.State = "spent";
            (row.Access, row.AccessUntil, row.Refresh, row.Claim, row.ClaimedUntil) = (null, null, null, null, null);
        }
    }

    private Row Kept(OAuthGrantKey key, OperationContext call)
    {
        if (Find(key, call) is { } row)
        {
            return row;
        }
        return _grants[(key.Provider, key.Connection)] = new Row { Home = Home(call) };
    }

    /// <summary>The grant's row, kept under the home it was first kept in: asked from another, refused, never a second grant.</summary>
    private Row? Find(OAuthGrantKey key, OperationContext call)
    {
        if (!_grants.TryGetValue((key.Provider, key.Connection), out var row))
        {
            return null;
        }
        return row.Home == Home(call)
            ? row
            : throw new InvalidOperationException(OAuthGrantChecks.GrantKeptElsewhere.Format(call.Descriptor.Name, key.Provider, key.Row.Connection, Home(call)));
    }

    private static string Home(OperationContext call) => call.Scope.Key ?? "";

    private static DateTimeOffset? Until(OAuthSealedTokens? tokens, DateTimeOffset arrived) =>
        tokens?.Access is not null && tokens.AccessLeft() is { } left ? arrived + left : null;

    /// <summary>What's kept is its own bytes, never a caller's.</summary>
    private static byte[]? Copy(byte[]? bytes) => bytes?.ToArray();

    private sealed class End(OAuthGrantsInMemory ledger, OAuthGrantKey key, OperationContext call, Guid claim, long generation) : IOAuthGrantEnd
    {
        public Task<OAuthHanded> HandAsync(CancellationToken ct) => Task.FromResult(ledger.Handed(key, call, generation, claim));

        public Task<OAuthDecided> EndAsync(OAuthEnd end, CancellationToken ct) => Task.FromResult(ledger.Ended(key, call, claim, generation, end));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Row
    {
        public required string Home { get; init; }

        public long Consent { get; set; }

        public long? Pending { get; set; }

        public long Generation { get; set; }

        public long Issuance { get; set; }

        public string State { get; set; } = "none";

        public byte[]? Access { get; set; }

        public DateTimeOffset? AccessUntil { get; set; }

        public byte[]? Refresh { get; set; }

        public Guid? Claim { get; set; }

        public DateTimeOffset? ClaimedUntil { get; set; }

        public Guid? EndedClaim { get; set; }

        /// <summary>Whether the pending turn was taken to wait for the app's decision.</summary>
        public bool PendingStaged { get; set; }

        /// <summary>The turn whose consent waits for the app's decision, its tokens beside the ones sent.</summary>
        public long? Staged { get; set; }

        public byte[]? StagedAccess { get; set; }

        public DateTimeOffset? StagedAccessUntil { get; set; }

        public byte[]? StagedRefresh { get; set; }

        public DateTimeOffset? StagedUntil { get; set; }
    }
}

/// <summary>A node a grant ledger is checked on: its ledger and seal, and a step run as an operation in a scope, committed after.</summary>
internal interface IOAuthGrantNode
{
    IOAuthGrantLedger Ledger { get; }

    IOAuthGrantSeal Seal { get; }

    /// <summary>
    /// <paramref name="step"/> run as an operation's handler in <paramref name="scope"/>, its unit committed after, or
    /// rolled back when <paramref name="rollBack"/> or the step throws.
    /// </summary>
    Task<T> InAsync<T>(WorkScope scope, Func<OperationContext, Task<T>> step, CancellationToken ct, bool rollBack = false);
}

/// <summary>A node over a composition's own unit of work, as an operation's handler has it.</summary>
internal sealed class ComposedNode(IServiceProvider services) : IOAuthGrantNode
{
    public IOAuthGrantLedger Ledger => services.GetRequiredService<IOAuthGrantLedger>();

    public IOAuthGrantSeal Seal => services.GetRequiredService<IOAuthGrantSeal>();

    public async Task<T> InAsync<T>(WorkScope scope, Func<OperationContext, Task<T>> step, CancellationToken ct, bool rollBack = false)
    {
        await using var di = services.CreateAsyncScope();
        var principal = new SystemPrincipal("oauth-conformance");
        await using var unit = await di.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(scope, principal, Unwitnessed.Instance, ct);
        var call = OAuthGrantConformance.Call(principal, scope);
        call.Unit = unit;
        var answer = await step(call);
        if (!rollBack)
        {
            await unit.CommitAsync(ct);
        }
        return answer;
    }
}

/// <summary>
/// A node over a ledger alone, with no store to transact in: what the in-memory ledger is checked on. Nothing rolls back
/// here, a disconnect included, so what an operation's rollback restores is held by Postgres's tests alone.
/// </summary>
internal sealed class LedgerNode(IOAuthGrantLedger ledger, IOAuthGrantSeal seal) : IOAuthGrantNode
{
    public IOAuthGrantLedger Ledger => ledger;

    public IOAuthGrantSeal Seal => seal;

    public async Task<T> InAsync<T>(WorkScope scope, Func<OperationContext, Task<T>> step, CancellationToken ct, bool rollBack = false)
    {
        var call = OAuthGrantConformance.Call(new SystemPrincipal("oauth-conformance"), scope);
        call.Unit = new NoUnit(scope);
        return await step(call);
    }

    /// <summary>A unit with nothing behind it: the in-memory ledger keeps grants beside no transaction.</summary>
    private sealed class NoUnit(WorkScope scope) : IUnitOfWork
    {
        public WorkScope Scope => scope;

        public void Name(IVersionedOperation operation) => throw new NotSupportedException();

        public void NameRead(IOperation operation) => throw new NotSupportedException();

        public void Expect() => throw new NotSupportedException();

        public void Audit(AuditEntry entry) => throw new NotSupportedException();

        public Task<IdempotencyClaim> ClaimAsync(IdempotencyKey key, CancellationToken ct) => throw new NotSupportedException();

        public void Keep(IdempotencyKey key, string? result) => throw new NotSupportedException();

        public Task<Beside> BesideAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<ReadGeneration?> ReadGenerationAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task SweepProcessKeysAsync(string jobs, CancellationToken ct) => throw new NotSupportedException();

        public Task ExpireKeptAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>
/// A ledger as the store sees it: every token it's handed, and every refresh token it hands out, recorded, so a check reads
/// what reached the store and what left it, never what the caller meant to send. <see cref="FailEnd"/> fails the next end,
/// before or after the ledger applied it, as a write whose commit failed or whose answer was lost.
/// </summary>
internal sealed class RecordingLedger(IOAuthGrantLedger ledger) : IOAuthGrantLedger
{
    private readonly Lock _lock = new();
    private readonly List<byte[]> _handed = [];
    private int _claims;
    private int _ends;
    private int _unanswered;
    private int _hands;

    /// <summary>Every token the ledger was handed to keep, as it was handed.</summary>
    public IReadOnlyList<byte[]> Handed
    {
        get
        {
            lock (_lock)
            {
                return [.. _handed];
            }
        }
    }

    public int Claims => Volatile.Read(ref _claims);

    /// <summary>Whether the next end fails before the ledger applies it, after, or not at all.</summary>
    public Fault FailEnd { get; set; }

    /// <summary>Run as the next failing end fails, before it throws: what happens in the caller's unit between its attempts.</summary>
    public Func<Task>? AsItFails { get; set; }

    /// <summary>How long each end waits before reaching the ledger, as one waiting on a connection from its pool does.</summary>
    public TimeSpan DelayEnd { get; set; }

    /// <summary>How many ends reached the ledger.</summary>
    public int Ends => Volatile.Read(ref _ends);

    /// <summary>
    /// Run as the store answers a send's question, with the answer's name as the database names it (<c>claimed</c>, <c>wait</c>),
    /// before the caller has it: a test waits on it, or moves its clock, where a call stands.
    /// </summary>
    public Func<string, Task>? AsDecided { get; set; }

    /// <summary>Run as an end has reached the ledger and been answered.</summary>
    public Action? Ended { get; set; }

    /// <summary>Run as each end is handed its tokens, before it reaches the ledger: time a test moves then is the write's.</summary>
    public Func<Task>? AsEnding { get; set; }

    /// <summary>How many handoffs to the wire were asked of the ledger: a token's, and a refresh form's under its claim.</summary>
    public int Hands => Volatile.Read(ref _hands);

    public bool Durable => ledger.Durable;

    public Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct) =>
        ledger.BeginConsentAsync(key, codeDigest, call, ct);

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct)
    {
        Record(tokens);
        return Faulted(() => ledger.EndConsentAsync(key, turn, tokens, call, ct));
    }

    public Task<bool> StageConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, TimeSpan lifetime, OperationContext call, CancellationToken ct)
    {
        Record(tokens);
        return Faulted(() => ledger.StageConsentAsync(key, turn, tokens, lifetime, call, ct));
    }

    public Task<OAuthConfirmed> ConfirmAsync(OAuthGrantKey key, long turn, long? continues, OperationContext call, CancellationToken ct) =>
        ledger.ConfirmAsync(key, turn, continues, call, ct);

    public Task RejectAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct) => ledger.RejectAsync(key, turn, call, ct);

    public Task<long> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.GenerationAsync(key, call, ct);

    public Task<OAuthStaged?> StagedAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct) => ledger.StagedAsync(key, turn, call, ct);

    public Task<bool> StagedHandAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        Interlocked.Increment(ref _hands);
        return ledger.StagedHandAsync(key, turn, call, ct);
    }

    public async Task<OAuthDecided> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct)
    {
        var decided = await ledger.DecideAsync(key, ask, lease, skew, call, ct);
        if (decided is OAuthDecided.Claimed claimed)
        {
            Interlocked.Increment(ref _claims);
            decided = claimed with { End = new Ending(this, claimed.End) };
        }
        if (AsDecided is { } told)
        {
            await told(Label(decided));
        }
        return decided;
    }

    public Task<OAuthHanded> HandAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct)
    {
        Interlocked.Increment(ref _hands);
        return ledger.HandAsync(key, generation, call, ct);
    }

    public Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.DisconnectAsync(key, call, ct);

    public Task<bool> BeginAttemptAsync(OAuthGrantKey key, OAuthAttempt attempt, OperationContext call, CancellationToken ct) =>
        ledger.BeginAttemptAsync(key, attempt, call, ct);

    public Task<OAuthAttemptFound?> ReadAttemptAsync(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call, CancellationToken ct) =>
        ledger.ReadAttemptAsync(provider, stateDigest, caller, call, ct);

    public Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, OAuthAttemptCaller caller, byte[] codeDigest, bool staged,
        OperationContext call, CancellationToken ct) => ledger.FinishAttemptAsync(key, attempt, caller, codeDigest, staged, call, ct);

    /// <summary>A decision's name as <c>levee_oauth_verdict</c> has it.</summary>
    public static string Label(OAuthDecided decided) => decided.Match(_ => "send", _ => "claimed", _ => "wait", _ => "released", _ => "superseded", _ => "required");

    private void Record(OAuthSealedTokens? tokens)
    {
        lock (_lock)
        {
            foreach (var bytes in new[] { tokens?.Access, tokens?.Refresh }.OfType<byte[]>())
            {
                _handed.Add(bytes.ToArray());
            }
        }
    }

    private async Task<T> Faulted<T>(Func<Task<T>> end)
    {
        var fault = FailEnd;
        FailEnd = fault == Fault.Unanswered && Interlocked.Increment(ref _unanswered) % 2 == 1 ? fault : Fault.None;
        if (fault != Fault.None && AsItFails is { } meanwhile)
        {
            AsItFails = null;
            await meanwhile();
        }
        if (fault is Fault.BeforeCommit or Fault.Unanswered)
        {
            throw new IOException("The store's connection broke before the end committed.");
        }
        await Task.Delay(DelayEnd);
        Interlocked.Increment(ref _ends);
        var ended = await end();
        Ended?.Invoke();
        if (fault == Fault.AnswerLost)
        {
            throw new IOException("The store's connection broke after the end committed.");
        }
        return ended;
    }

    /// <summary>A claim's end as the store sees it: what it's handed recorded, and failed as the test says.</summary>
    private sealed class Ending(RecordingLedger recording, IOAuthGrantEnd end) : IOAuthGrantEnd
    {
        public Task<OAuthHanded> HandAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref recording._hands);
            return end.HandAsync(ct);
        }

        public async Task<OAuthDecided> EndAsync(OAuthEnd ended, CancellationToken ct)
        {
            recording.Record((ended as OAuthEnd.Refreshed)?.Tokens);
            if (recording.AsEnding is { } ending)
            {
                await ending();
            }
            return await recording.Faulted(() => end.EndAsync(ended, ct));
        }

        public ValueTask DisposeAsync() => end.DisposeAsync();
    }

    internal enum Fault
    {
        None,
        BeforeCommit,
        AnswerLost,

        /// <summary>Both tries of the next end fail before they commit: the store never answers it.</summary>
        Unanswered,
    }
}

/// <summary>
/// What every grant ledger Levee ships holds, checked through <see cref="OAuthGrants"/> as a send uses it, on two nodes over
/// one store: run against the in-memory ledger and Postgres's. It throws, naming the guarantee, at the first one broken.
/// Each run uses tenants and rows of its own, so it's run against a store in use. Postgres's needs the table its keys name,
/// <see cref="Table"/>, isolated by scope.
/// </summary>
internal static class OAuthGrantConformance
{
    /// <summary>The table the checks' rows are in: Postgres keeps a grant only on a row its table isolates.</summary>
    public const string Table = "levee_conformance_connections";

    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(1);

    /// <summary>The turn a consent's begin took, null when it took none.</summary>
    internal static async Task<OAuthConsentTurn?> TurnOf(Task<OAuthConsentBegun> begun) => (await begun).Turn;

    public static async Task CheckAsync(IOAuthGrantNode node, IOAuthGrantNode other, CancellationToken ct)
    {
        var run = new Run(node, other);
        try
        {
            await run.KeysApartAsync(ct);
            await run.CodeOnceAsync(ct);
            await run.ConsentFencedAsync(ct);
            await run.RefreshClaimedOnceAsync(ct);
            await run.OneClaimOfManyAsync(ct);
            await run.LeaseRanOutAsync(ct);
            await run.SpentAndUnsentAsync(ct);
            await run.NewerIssuanceAsync(ct);
            await run.ConsentChangedAsync(ct);
            await run.RecoveredWritesAsync(ct);
            await run.LifetimeKeptAsync(ct);
            await run.AccessOnlyAsync(ct);
            await run.ScopesRefusedAsync(ct);
            await run.StagedApartAsync(ct);
            run.Sealed();
        }
        finally
        {
            await run.DisposeAsync();
        }
    }

    internal static OperationContext Call(Principal principal, WorkScope scope)
    {
        var descriptor = new OperationDescriptor<IOperation<Unit>, Unit>("oauth.conformance", "A grant ledger's conformance.", "test", Effects.Write | Effects.External,
            Idempotency.Idempotent, platform: scope.Platform, @internal: true, metadata: [], errors: [], callerScoped: false, unscoped: scope.Unscoped,
            resultNullable: false, scope.Parent is null ? ScopeLevel.Partition : ScopeLevel.Parent);
        return new OperationContext(principal, descriptor, scope, DateTimeOffset.UtcNow);
    }

    private sealed class Run : IAsyncDisposable
    {
        private readonly (IOAuthGrantNode Node, RecordingLedger Ledger, OAuthGrants Grants)[] _nodes;
        private readonly List<string> _plain = [];
        private readonly List<IOAuthGrantEnd> _ends = [];
        private readonly string _id = Guid.NewGuid().ToString("N")[..12];
        private int _next;

        public Run(IOAuthGrantNode node, IOAuthGrantNode other)
        {
            _nodes = [.. new[] { node, other }.Select(n =>
            {
                var recording = new RecordingLedger(n.Ledger);
                return (n, recording, new OAuthGrants(recording, n.Seal, TimeProvider.System));
            })];
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var end in _ends)
            {
                await end.DisposeAsync();
            }
        }

        private OAuthGrants A => _nodes[0].Grants;

        private WorkScope Tenant(string name) => new($"{name}-{_id}", ReadOnly: false);

        private static OAuthGrantKey Key(string provider = "conformance") =>
            OAuthGrantKey.Of(provider, new OAuthConnectionRow("levee", "public", Table, Guid.CreateVersion7(), Guid.CreateVersion7()));

        private string Code() => $"code-{_id}-{Interlocked.Increment(ref _next)}";

        private OAuthIssued Issued(string name, TimeSpan? lifetime = null, bool refresh = true)
        {
            var access = $"access-{name}-{_id}";
            var refreshed = refresh ? $"refresh-{name}-{_id}" : null;
            lock (_plain)
            {
                _plain.Add(access);
                if (refreshed is not null)
                {
                    _plain.Add(refreshed);
                }
            }
            return new OAuthIssued(new OAuthToken(access), lifetime ?? TimeSpan.FromHours(1), refreshed is null ? null : new OAuthToken(refreshed),
                TimeProvider.System.GetTimestamp());
        }

        private string Plain(string name) => $"access-{name}-{_id}";

        private Task<T> On<T>(int node, WorkScope scope, Func<OAuthGrants, OperationContext, Task<T>> step, CancellationToken ct, bool rollBack = false) =>
            _nodes[node].Node.InAsync(scope, call => step(_nodes[node].Grants, call), ct, rollBack);

        private async Task<OAuthVerdict> DecideAsync(int node, WorkScope scope, OAuthGrantKey key, OAuthAsk ask, CancellationToken ct, TimeSpan? lease = null)
        {
            var verdict = await On(node, scope, (g, call) => g.DecideAsync(key, ask, lease ?? Lease, Skew, call, ct), ct);
            if (verdict is OAuthVerdict.Claimed { Claim.End: var end })
            {
                lock (_ends)
                {
                    _ends.Add(end);
                }
            }
            return verdict;
        }

        private Task<OAuthVerdict> FreshAsync(int node, WorkScope scope, OAuthGrantKey key, CancellationToken ct) => DecideAsync(node, scope, key, new OAuthAsk.Fresh(), ct);

        /// <summary>A refresh of <paramref name="sent"/>'s issuance, as a call the vendor refused it to asks: claimed, or how it was found.</summary>
        private Task<OAuthVerdict> RefusedAsync(int node, WorkScope scope, OAuthGrantKey key, OAuthVerdict.Send sent, CancellationToken ct, TimeSpan? lease = null) =>
            DecideAsync(node, scope, key, new OAuthAsk.Held(sent.Generation, sent.Issuance), ct, lease);

        private Task<OAuthVerdict> RefreshedAsync(int node, WorkScope scope, OAuthVerdict claimed, OAuthIssued issued, CancellationToken ct) =>
            On(node, scope, (g, call) => g.RefreshedAsync(Claim(claimed), issued, call), ct);

        private Task<OAuthVerdict> UnsentAsync(int node, WorkScope scope, OAuthVerdict claimed, CancellationToken ct) =>
            On(node, scope, (g, call) => g.UnsentAsync(Claim(claimed), call), ct);

        private Task<OAuthVerdict> SpentAsync(int node, WorkScope scope, OAuthVerdict claimed, CancellationToken ct) =>
            On(node, scope, (g, call) => g.SpentAsync(Claim(claimed), call), ct);

        private Task<OAuthHanded> HandsAsync(int node, WorkScope scope, OAuthGrantKey key, long generation, CancellationToken ct) =>
            On(node, scope, (g, call) => g.HandsAsync(key, generation, call, ct), ct);

        /// <summary>A connection consented to on node 0: what it sends after.</summary>
        private async Task<OAuthVerdict.Send> ConnectAsync(WorkScope scope, OAuthGrantKey key, string name, CancellationToken ct, TimeSpan? lifetime = null, bool refresh = true)
        {
            var turn = await On(0, scope, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            Hold(turn is not null, "a code not seen before takes a consent's turn", key);
            Hold(await On(0, scope, (g, call) => g.EndConsentAsync(key, turn!, Issued(name, lifetime, refresh), call), ct) == OAuthKept.Kept, "a consent's end under its pending turn is kept", key);
            return Sent(await FreshAsync(0, scope, key, ct), $"a consent's token is sent after it ({name})", key);
        }

        /// <summary>The claim a verdict made: one that didn't is a guarantee broken.</summary>
        private static OAuthRefreshClaim Claim(OAuthVerdict found) =>
            (found as OAuthVerdict.Claimed)?.Claim ?? throw new InvalidOperationException($"A refresh expected to claim was found {found}.");

        private static OAuthVerdict.Send Sent(OAuthVerdict found, string guarantee, OAuthGrantKey key)
        {
            Hold(found is OAuthVerdict.Send, $"{guarantee}, not {found}", key);
            return (OAuthVerdict.Send)found;
        }

        private static string? Access(OAuthVerdict found) => (found as OAuthVerdict.Send)?.Access.Value;

        /// <summary>Whether <paramref name="ask"/> is refused for asking of a grant kept under another scope.</summary>
        private static async Task<bool> RefusedElsewhereAsync<T>(Func<Task<T>> ask)
        {
            try
            {
                await ask();
                return false;
            }
            catch (InvalidOperationException e) when (e.Message.Contains("is kept under the scope its row was first consented in", StringComparison.Ordinal))
            {
                return true;
            }
        }

        public async Task KeysApartAsync(CancellationToken ct)
        {
            var (tenant, another) = (Tenant("t"), Tenant("u"));
            var key = Key();
            var connected = await ConnectAsync(tenant, key, "apart", ct);
            Hold(connected.Access.Value == Plain("apart"), "a consent's access token is sent as it was issued", key);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("apart"), "another node sends the grant one kept", key);
            Hold(await RefusedElsewhereAsync(() => FreshAsync(1, another, key, ct)), "another scope's ask of a scope's grant is refused, never a grant of its own", key);
            Hold(await FreshAsync(1, tenant, OAuthGrantKey.Of("conformance-other", key.Row), ct) is OAuthVerdict.Required, "another provider has none of a provider's grant", key);
            Hold(await FreshAsync(1, tenant, OAuthGrantKey.Of(key.Provider, key.Row with { Key = Guid.CreateVersion7() }), ct) is OAuthVerdict.Required,
                "another row has none of a row's grant", key);
            Hold(await RefusedElsewhereAsync(() => FreshAsync(1, new WorkScope(null, ReadOnly: false) { Unscoped = true }, key, ct)),
                "an unscoped operation's ask of a scope's grant is refused", key);
            Hold(await RefusedElsewhereAsync(() => On(1, another, async (g, call) => { await g.DisconnectAsync(key, call, ct); return 0; }, ct)),
                "another scope's disconnect of a scope's grant is refused", key);
            Hold(Access(await FreshAsync(0, tenant, key, ct)) == Plain("apart"), "a grant another scope was refused is its own scope's still", key);
        }

        public async Task CodeOnceAsync(CancellationToken ct)
        {
            var tenant = Tenant("c");
            var key = Key();
            var code = Code();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var both = Enumerable.Range(0, 2).Select(n => Task.Run(async () =>
            {
                await gate.Task;
                return await On(n, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, code, call, ct)), ct);
            }, ct)).ToList();
            gate.SetResult();
            var turns = await Task.WhenAll(both);
            Hold(turns.Count(t => t is not null) == 1, $"a code delivered to two nodes at once takes one turn, not {turns.Count(t => t is not null)}", key);
            Hold(await On(1, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, code, call, ct)), ct) is null, "a code delivered again takes no turn", key);
            Hold(await On(0, Tenant("d"), (g, call) => TurnOf(g.BeginConsentAsync(Key(), code, call, ct)), ct) is null, "a code recorded in one scope takes no turn in another", key);
        }

        public async Task ConsentFencedAsync(CancellationToken ct)
        {
            var tenant = Tenant("f");
            var key = Key();
            var first = await On(0, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            var second = await On(1, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            Hold(await On(0, tenant, (g, call) => g.EndConsentAsync(key, first!, Issued("first"), call), ct) == OAuthKept.Superseded, "a consent's end after a newer consent's turn writes nothing", key);
            Hold(await FreshAsync(0, tenant, key, ct) is OAuthVerdict.Required, "a first consent under way sends nothing", key);
            Hold(await On(1, tenant, (g, call) => g.EndConsentAsync(key, second!, Issued("second"), call), ct) == OAuthKept.Kept, "the newest consent's end is kept", key);
            var connected = Sent(await FreshAsync(0, tenant, key, ct), "the newest consent's token is sent", key);
            Hold(connected.Generation == second!.Turn && connected.Access.Value == Plain("second"), "a consent's end is the generation of its turn", key);

            // Its answer lost, the end sent again after a refresh rotated the grant: acknowledged, nothing written again.
            var claimed = await RefusedAsync(0, tenant, key, connected, ct);
            Hold(Access(await RefreshedAsync(0, tenant, claimed, Issued("rotated"), ct)) == Plain("rotated"), "a refresh under its claim is kept and sent", key);
            Hold(await On(1, tenant, (g, call) => g.EndConsentAsync(key, second, Issued("replayed"), call), ct) == OAuthKept.Kept, "a consent's end sent again is acknowledged", key);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("rotated"), "a consent's end sent again writes nothing over a later refresh", key);

            var reconnect = await On(0, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("rotated"), "a reconnect under way sends the grant it would replace", key);
            await On(1, tenant, async (g, call) => { await g.DisconnectAsync(key, call, ct); return 0; }, ct);
            Hold(await On(0, tenant, (g, call) => g.EndConsentAsync(key, reconnect!, Issued("late"), call), ct) == OAuthKept.Superseded, "a consent's end after a disconnect writes nothing", key);
            Hold(await FreshAsync(0, tenant, key, ct) is OAuthVerdict.Required, "a disconnected grant sends nothing", key);
            Hold(await DecideAsync(0, tenant, key, new OAuthAsk.Held(connected.Generation, null), ct) is OAuthVerdict.Superseded,
                "a disconnect is a generation past the grant's", key);
        }

        public async Task RefreshClaimedOnceAsync(CancellationToken ct)
        {
            var tenant = Tenant("r");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "r0", ct);
            var claimed = await RefusedAsync(0, tenant, key, read, ct);
            Hold((claimed as OAuthVerdict.Claimed)?.Claim.Refresh.Value == $"refresh-r0-{_id}", "a claim hands out the refresh token the consent kept", key);
            Hold(await RefusedAsync(1, tenant, key, read, ct) is OAuthVerdict.Wait, "a refresh claimed on one node is waited out on another, committed before its exchange", key);
            Hold(await FreshAsync(1, tenant, key, ct) is OAuthVerdict.Wait, "a send during a refresh waits it out, never sending the token it replaces", key);
            Hold(Access(await RefreshedAsync(0, tenant, claimed, Issued("r1"), ct)) == Plain("r1"), "a refresh's end under its claim is kept, and its token sent", key);
            Hold(Access(await RefreshedAsync(1, tenant, claimed, Issued("r1-again"), ct)) == Plain("r1"),
                "a refresh's end sent again under its claim is acknowledged, the first's token sent", key);
            var after = Sent(await FreshAsync(1, tenant, key, ct), "a refreshed grant sends", key);
            Hold(after.Issuance == read.Issuance + 1 && after.Access.Value == Plain("r1"), "a refresh's end is one issuance, applied once", key);
            var next = await RefusedAsync(1, tenant, key, after, ct);
            Hold((next as OAuthVerdict.Claimed)?.Claim.Refresh.Value == $"refresh-r1-{_id}", "the next claim hands out the refresh token the vendor rotated to", key);
            Hold(await RefreshedAsync(1, tenant, next, Issued("r2") with { Refresh = null }, ct) is OAuthVerdict.Send, "a refresh the vendor didn't rotate is kept", key);
            var unrotated = Sent(await FreshAsync(0, tenant, key, ct), "an unrotated refresh sends", key);
            var kept = await RefusedAsync(0, tenant, key, unrotated, ct);
            Hold((kept as OAuthVerdict.Claimed)?.Claim.Refresh.Value == $"refresh-r1-{_id}", "a refresh token the vendor didn't rotate is kept as it was", key);
        }

        public async Task OneClaimOfManyAsync(CancellationToken ct)
        {
            var tenant = Tenant("m");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "m0", ct);
            var before = _nodes.Sum(n => n.Ledger.Claims);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var all = Enumerable.Range(0, 8).Select(n => Task.Run(async () =>
            {
                await gate.Task;
                return await RefusedAsync(n % 2, tenant, key, read, ct);
            }, ct)).ToList();
            gate.SetResult();
            var found = await Task.WhenAll(all);
            var claims = found.Count(f => f is OAuthVerdict.Claimed);
            Hold(claims == 1 && _nodes.Sum(n => n.Ledger.Claims) - before == 1, $"eight refreshes of one issuance at once, on two nodes, make one claim, not {claims}", key);
            Hold(found.All(f => f is OAuthVerdict.Claimed or OAuthVerdict.Wait), "the rest wait it out", key);
        }

        public async Task LeaseRanOutAsync(CancellationToken ct)
        {
            var tenant = Tenant("l");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "l0", ct);
            var claimed = await RefusedAsync(0, tenant, key, read, ct, TimeSpan.FromMilliseconds(300));
            await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            Hold(await HandsAsync(1, tenant, key, read.Generation, ct) == OAuthHanded.Required, "a token whose grant's refresh lease ran out isn't handed to the wire", key);
            Hold(await RefreshedAsync(0, tenant, claimed, Issued("l1"), ct) is OAuthVerdict.Required, "a refresh whose lease ran out writes nothing, and sends nothing", key);
            Hold(await FreshAsync(1, tenant, key, ct) is OAuthVerdict.Required, "a claim whose lease ran out is spent", key);
            Hold(await RefusedAsync(1, tenant, key, read, ct) is OAuthVerdict.Required, "a spent refresh token is never handed out again", key);
        }

        public async Task SpentAndUnsentAsync(CancellationToken ct)
        {
            var tenant = Tenant("s");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "s0", ct);
            var claimed = await RefusedAsync(0, tenant, key, read, ct);
            Hold(await UnsentAsync(0, tenant, claimed, ct) is OAuthVerdict.Released, "a refresh that sent nothing ends, with nothing to send", key);
            var again = await RefusedAsync(1, tenant, key, read, ct);
            Hold((again as OAuthVerdict.Claimed)?.Claim.Refresh.Value == $"refresh-s0-{_id}", "a refresh token that was never sent is the next claim's", key);
            Hold(await SpentAsync(1, tenant, again, ct) is OAuthVerdict.Required, "a refresh that may have reached the vendor ends spent", key);
            Hold(await FreshAsync(0, tenant, key, ct) is OAuthVerdict.Required, "a spent grant sends nothing", key);
            Hold(await RefusedAsync(0, tenant, key, read, ct) is OAuthVerdict.Required, "a spent refresh token is never handed out again", key);
            Hold((await ConnectAsync(tenant, key, "s1", ct)).Access.Value == Plain("s1"), "a new consent connects a spent grant", key);
        }

        public async Task NewerIssuanceAsync(CancellationToken ct)
        {
            var tenant = Tenant("n");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "n0", ct);
            var claimed = await RefusedAsync(0, tenant, key, read, ct);
            await RefreshedAsync(0, tenant, claimed, Issued("n1"), ct);
            Hold(Access(await RefusedAsync(1, tenant, key, read, ct)) == Plain("n1"), "a refresh of an issuance since replaced is sent the newer", key);

            // The newer one has ended: refreshed as the caller's own would be, or found as it stands.
            var ended = Key();
            var stale = await ConnectAsync(tenant, ended, "e0", ct);
            var first = await RefusedAsync(0, tenant, ended, stale, ct);
            await RefreshedAsync(0, tenant, first, Issued("e1", TimeSpan.FromMilliseconds(400)), ct);
            await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            var second = await RefusedAsync(1, tenant, ended, stale, ct);
            Hold((second as OAuthVerdict.Claimed)?.Claim.Refresh.Value == $"refresh-e1-{_id}", "a refresh of a replaced issuance whose replacement has ended claims", ended);
            Hold(await RefusedAsync(0, tenant, ended, stale, ct) is OAuthVerdict.Wait, "a refresh of a replaced issuance waits out its replacement's refresh", ended);
            await SpentAsync(1, tenant, second, ct);
            Hold(await RefusedAsync(0, tenant, ended, stale, ct) is OAuthVerdict.Required, "a refresh of a replaced issuance finds its replacement spent", ended);

            // Refused, then let go unsent by another: the refused token is never sent back.
            var refused = Key();
            var held = await ConnectAsync(tenant, refused, "x0", ct);
            var let = await RefusedAsync(0, tenant, refused, held, ct);
            await UnsentAsync(0, tenant, let, ct);
            Hold(await RefusedAsync(1, tenant, refused, held, ct) is OAuthVerdict.Claimed, "a refresh after another's let go unsent claims, never the refused token back", refused);

            // The issuance a call was refused is kept across its wait: a newer one let go unsent by another is still sent to it.
            var kept = Key();
            var one = await ConnectAsync(tenant, kept, "k0", ct);
            await RefreshedAsync(0, tenant, await RefusedAsync(0, tenant, kept, one, ct), Issued("k1"), ct);
            var two = Sent(await FreshAsync(1, tenant, kept, ct), "a refreshed grant sends", kept);
            var other = await RefusedAsync(1, tenant, kept, two, ct);
            Hold(await RefusedAsync(0, tenant, kept, one, ct) is OAuthVerdict.Wait, "a call refused an older issuance waits out another's refresh", kept);
            await UnsentAsync(1, tenant, other, ct);
            Hold(Access(await RefusedAsync(0, tenant, kept, one, ct)) == Plain("k1"), "a call refused an older issuance is sent the newer one a refresh let go", kept);
        }

        public async Task ConsentChangedAsync(CancellationToken ct)
        {
            var tenant = Tenant("g");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "g0", ct);
            var claimed = await RefusedAsync(0, tenant, key, read, ct);
            var reconnected = await ConnectAsync(tenant, key, "g1", ct);
            Hold(reconnected.Generation > read.Generation, "a reconnect is a generation past the one it replaces", key);
            Hold(await RefreshedAsync(0, tenant, claimed, Issued("g-late"), ct) is OAuthVerdict.Superseded,
                "a refresh claimed before a reconnect writes nothing after it, and sends nothing", key);
            Hold(await RefusedAsync(1, tenant, key, read, ct) is OAuthVerdict.Superseded, "a call holding a consent since replaced finds it superseded", key);
            Hold(await HandsAsync(1, tenant, key, read.Generation, ct) == OAuthHanded.Superseded, "a token of a consent since replaced isn't handed to the wire", key);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("g1"), "a reconnect's grant is the one sent after it", key);

            // Disconnected on another node after the call read its consent: superseded, as a reconnect is, never consent required.
            var gone = Key();
            var before = await ConnectAsync(tenant, gone, "d0", ct);
            await On(1, tenant, async (g, call) => { await g.DisconnectAsync(gone, call, ct); return 0; }, ct);
            Hold(await DecideAsync(0, tenant, gone, new OAuthAsk.Held(before.Generation, null), ct) is OAuthVerdict.Superseded,
                "a call holding a consent disconnected since finds it superseded", gone);
            Hold(await HandsAsync(0, tenant, gone, before.Generation, ct) == OAuthHanded.Superseded, "a token of a consent disconnected since isn't handed to the wire", gone);
            Hold(await HandsAsync(0, tenant, key, reconnected.Generation, ct) == OAuthHanded.Stands, "a token of the consent that stands is handed to the wire", key);
        }

        public async Task RecoveredWritesAsync(CancellationToken ct)
        {
            var tenant = Tenant("w");
            foreach (var fault in new[] { RecordingLedger.Fault.BeforeCommit, RecordingLedger.Fault.AnswerLost })
            {
                var key = Key();
                var read = await ConnectAsync(tenant, key, $"w{fault}", ct);
                var claimed = await RefusedAsync(0, tenant, key, read, ct);
                _nodes[0].Ledger.FailEnd = fault;
                Hold(Access(await RefreshedAsync(0, tenant, claimed, Issued($"w{fault}1"), ct)) == Plain($"w{fault}1"),
                    $"a refresh's end that failed ({fault}) is kept by its second write under the same claim", key);
                var after = Sent(await FreshAsync(1, tenant, key, ct), "a recovered refresh sends", key);
                Hold(after.Issuance == read.Issuance + 1 && after.Access.Value == Plain($"w{fault}1"), $"a refresh's end recovered ({fault}) is applied once", key);
            }

            // Neither try reaches the store: nothing proves the consent stands, so nothing is sent.
            var unanswered = Key();
            var lost = await ConnectAsync(tenant, unanswered, "wu", ct);
            var lostClaim = await RefusedAsync(0, tenant, unanswered, lost, ct);
            _nodes[0].Ledger.FailEnd = RecordingLedger.Fault.Unanswered;
            Hold(await RefreshedAsync(0, tenant, lostClaim, Issued("wu1"), ct) is OAuthVerdict.Unanswered, "a refresh's end neither try of which was answered sends nothing", unanswered);

            // Disconnected by its own unit between a failed attempt and the next: no second attempt, which would wait on that unit's lock.
            var disconnected = Key();
            var held = await ConnectAsync(tenant, disconnected, "wd", ct);
            var claim = await RefusedAsync(0, tenant, disconnected, held, ct);
            var ends = _nodes[0].Ledger.Ends;
            var kept = await On(0, tenant, async (g, call) =>
            {
                _nodes[0].Ledger.FailEnd = RecordingLedger.Fault.BeforeCommit;
                _nodes[0].Ledger.AsItFails = () => g.DisconnectAsync(disconnected, call, ct);
                return await g.RefreshedAsync(Claim(claim), Issued("wd1"), call).WaitAsync(TimeSpan.FromSeconds(10), ct);
            }, ct, rollBack: true);
            Hold(kept is OAuthVerdict.Superseded && _nodes[0].Ledger.Ends == ends, "a refresh's end isn't tried again once its own unit disconnected the grant", disconnected);
        }

        public async Task LifetimeKeptAsync(CancellationToken ct)
        {
            var tenant = Tenant("t");
            var key = Key();
            var turn = await On(0, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            // Answered a second ago with a second's life: none of it is left by the write.
            var issued = Issued("ended", TimeSpan.FromSeconds(1)) with { AnsweredAt = TimeProvider.System.GetTimestamp() - TimeProvider.System.TimestampFrequency };
            await On(0, tenant, (g, call) => g.EndConsentAsync(key, turn!, issued, call), ct);
            Hold(await FreshAsync(1, tenant, key, ct) is OAuthVerdict.Claimed, "an access token whose life ran out before its write is kept as none, and refreshed", key);
            // Its write held up reaching the store (a pool's wait) past the token's end: kept as ended, not given its life again.
            var delayed = Key();
            var delayedTurn = await On(0, tenant, (g, call) => TurnOf(g.BeginConsentAsync(delayed, Code(), call, ct)), ct);
            _nodes[0].Ledger.DelayEnd = TimeSpan.FromMilliseconds(1500);
            try
            {
                await On(0, tenant, (g, call) => g.EndConsentAsync(delayed, delayedTurn!, Issued("delayed", TimeSpan.FromSeconds(1)), call), ct);
            }
            finally
            {
                _nodes[0].Ledger.DelayEnd = TimeSpan.Zero;
            }
            Hold(await FreshAsync(1, tenant, delayed, ct) is not OAuthVerdict.Send, "an access token's life is counted to when its write reaches the store, not when it was sealed", delayed);
            var lived = Key();
            var fresh = await ConnectAsync(tenant, lived, "lived", ct, TimeSpan.FromMinutes(10));
            Hold(fresh.AccessFor is { } left && left <= TimeSpan.FromMinutes(10) && left > TimeSpan.FromMinutes(9), "an access token is sent with what's left of its life", lived);
            // Refreshed to a life shorter than the skew: the refresh's own token is still sent, judged by its life alone.
            var brief = Key();
            var briefRead = await ConnectAsync(tenant, brief, "b0", ct);
            Hold(Access(await RefreshedAsync(0, tenant, await RefusedAsync(0, tenant, brief, briefRead, ct), Issued("b1", TimeSpan.FromSeconds(30)), ct)) == Plain("b1"),
                "a refresh's token is sent while it lives, whatever the skew", brief);
        }

        /// <summary>
        /// A consent the vendor issued no refresh token for: sent while it lives by the store's clock; retired on every node once
        /// it's ended or refused, and a newer consent's isn't.
        /// </summary>
        public async Task AccessOnlyAsync(CancellationToken ct)
        {
            var tenant = Tenant("o");
            var key = Key();
            var only = await ConnectAsync(tenant, key, "only", ct, TimeSpan.FromMinutes(10), refresh: false);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("only"), "a grant with nothing to renew it is sent while it lives, not retired", key);
            Hold(await RefusedAsync(1, tenant, key, only, ct) is OAuthVerdict.Required, "a grant with nothing to renew it, refused, is retired", key);
            Hold(await FreshAsync(0, tenant, key, ct) is OAuthVerdict.Required, "a retired grant sends nothing on every node", key);
            var reconnected = await ConnectAsync(tenant, key, "again", ct);
            Hold(await RefusedAsync(1, tenant, key, only, ct) is OAuthVerdict.Superseded && Access(await FreshAsync(1, tenant, key, ct)) == reconnected.Access.Value,
                "an old consent's refusal retires nothing of a newer one", key);
        }

        /// <summary>Refused before any store is reached, so no unit is needed to find it.</summary>
        public async Task ScopesRefusedAsync(CancellationToken ct)
        {
            var key = Key();
            foreach (var (scope, what) in new[]
            {
                (new WorkScope(null, ReadOnly: false), "a platform operation"),
                (new WorkScope(null, ReadOnly: false) { Parent = $"p-{_id}" }, "an operation at a parent's level"),
            })
            {
                var refused = false;
                try
                {
                    await A.DecideAsync(key, new OAuthAsk.Fresh(), Lease, Skew, Call(new SystemPrincipal("oauth-conformance"), scope), ct);
                }
                catch (InvalidOperationException e) when (e.Message.Contains("OAuth grant", StringComparison.Ordinal))
                {
                    refused = true;
                }
                Hold(refused, $"{what} reaches no grant", key);
            }
        }

        /// <summary>
        /// A turn taken to be kept at once is never staged, a rejection of a turn not staged changes nothing, and the generation read
        /// is the one sent. A staged turn is taken only by a callback's attempt on a row the app maps, which Postgres's tests hold.
        /// </summary>
        public async Task StagedApartAsync(CancellationToken ct)
        {
            var tenant = Tenant("t");
            var key = Key();
            var connected = await ConnectAsync(tenant, key, "staged-apart", ct);
            Hold(await On(1, tenant, (g, call) => g.GenerationAsync(key, call, ct), ct) == ConsentGeneration.Of(key, connected.Generation),
                "the generation read is the one sent", key);
            var turn = await On(0, tenant, (g, call) => TurnOf(g.BeginConsentAsync(key, Code(), call, ct)), ct);
            Hold(await On(0, tenant, (g, call) => g.StageConsentAsync(key, turn!, Issued("never-staged"), TimeSpan.FromMinutes(10), call), ct) == OAuthKept.Superseded,
                "a turn taken to be kept at once is never staged", key);
            await On(1, tenant, async (_, call) =>
            {
                await _nodes[1].Ledger.RejectAsync(key, turn!.Turn, call, ct);
                return Unit.Value;
            }, ct);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("staged-apart"), "a turn neither staged nor kept leaves the consent that stands sent", key);
            Hold(await On(0, tenant, (g, call) => g.EndConsentAsync(key, turn!, Issued("kept-at-once"), call), ct) == OAuthKept.Kept, "a turn rejected unstaged is still kept at once", key);
            Hold(Access(await FreshAsync(1, tenant, key, ct)) == Plain("kept-at-once"), "a turn kept at once is sent", key);
        }

        /// <summary>What the ledgers were handed: no token as it was issued, and each opened only under its own purposes.</summary>
        public void Sealed()
        {
            var handed = _nodes.SelectMany(n => n.Ledger.Handed).ToList();
            Hold(handed.Count > 0, "a ledger is handed what it keeps", null);
            foreach (var bytes in handed)
            {
                foreach (var plain in _plain)
                {
                    Hold(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(plain)) < 0, "a ledger is handed ciphertext alone, never a token as it was issued", null);
                }
            }
            var key = Key();
            var purposes = OAuthGrants.Purposes(key, $"t-{_id}", 1, OAuthGrants.Part.Refresh);
            var sealedBytes = _nodes[0].Node.Seal.Seal(purposes, "refresh"u8.ToArray());
            foreach (var (other, what) in new[]
            {
                (OAuthGrants.Purposes(key, $"u-{_id}", 1, OAuthGrants.Part.Refresh), "home"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of(key.Provider, key.Row with { Key = Guid.CreateVersion7() }), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "row"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of("conformance-other", key.Row), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "provider"),
                (OAuthGrants.Purposes(key, $"t-{_id}", 2, OAuthGrants.Part.Refresh), "generation"),
                (OAuthGrants.Purposes(key, $"t-{_id}", 1, OAuthGrants.Part.Access), "part"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of(key.Provider, key.Row with { Database = "elsewhere" }), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "database"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of(key.Provider, key.Row, "agent:conformance"), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "holder"),
            })
            {
                var opened = true;
                try
                {
                    _nodes[1].Node.Seal.Open(other, sealedBytes);
                }
                catch (CryptographicException)
                {
                    opened = false;
                }
                Hold(!opened, $"a token sealed for one {what} doesn't open as another's", key);
            }
            Hold(_nodes[1].Node.Seal.Open(purposes, sealedBytes).AsSpan().SequenceEqual("refresh"u8), "a token sealed on one node opens on another under its own purposes", key);
        }

        private static void Hold(bool holds, string guarantee, OAuthGrantKey? key)
        {
            if (!holds)
            {
                throw new InvalidOperationException($"The grant ledger doesn't hold that {guarantee}{(key is null ? "" : $" ({key})")}.");
            }
        }
    }
}
