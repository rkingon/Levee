using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// Connections' OAuth grants kept in memory, for tests: claimed, fenced and spent as the database's are, by the clock of its
/// own, and not durable, so a Host that keeps grants doesn't start on it. Shared by two compositions, it's two nodes' one store.
/// </summary>
internal sealed class OAuthGrantsInMemory(TimeProvider time) : IOAuthGrantLedger
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Scope, string Provider, string Connection), Row> _grants = [];
    private readonly HashSet<(string Provider, string Digest)> _codes = [];

    public bool Durable => false;

    public Task<OAuthGrantRow?> ReadAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (!_grants.TryGetValue(Of(key, call), out var row))
            {
                return Task.FromResult<OAuthGrantRow?>(null);
            }
            var state = Effective(row, now);
            var live = state is "connected" or "refreshing";
            return Task.FromResult<OAuthGrantRow?>(new OAuthGrantRow(row.Generation, row.Issuance, State(state), live ? Copy(row.Access) : null,
                live && row.Access is not null && row.AccessUntil is { } until ? until - now : null, live && row.Refresh is not null));
        }
    }

    public Task<long?> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_codes.Add((key.Provider, Convert.ToHexString(codeDigest))))
            {
                return Task.FromResult<long?>(null);
            }
            var row = Kept(key, call);
            row.Consent++;
            row.Pending = row.Consent;
            return Task.FromResult<long?>(row.Pending);
        }
    }

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct)
    {
        var arrived = time.GetUtcNow();
        lock (_lock)
        {
            if (!_grants.TryGetValue(Of(key, call), out var row))
            {
                return Task.FromResult(false);
            }
            if (row.Pending != turn)
            {
                return Task.FromResult(row.Generation == turn);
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

    public Task<OAuthRefreshBegun> BeginRefreshAsync(OAuthGrantKey key, long generation, long issuance, TimeSpan lease, bool refused, OperationContext call,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (!_grants.TryGetValue(Of(key, call), out var row) || row.State == "none")
            {
                return Answer(OAuthRefreshFound.None, row?.Generation ?? 0, row?.Issuance ?? 0);
            }
            if (row.Generation != generation)
            {
                return Answer(OAuthRefreshFound.Changed, row.Generation, row.Issuance);
            }
            if (Effective(row, now) == "spent" && row.State == "refreshing")
            {
                row.State = "spent";
                (row.Access, row.AccessUntil, row.Refresh, row.Claim, row.ClaimedUntil) = (null, null, null, null, null);
            }
            switch (row.State)
            {
                case "spent":
                    return Answer(OAuthRefreshFound.Spent, row.Generation, row.Issuance);
                case "refreshing":
                    return Answer(OAuthRefreshFound.InFlight, row.Generation, row.Issuance);
            }
            if (row.Issuance != issuance && row.Access is not null && (row.AccessUntil is not { } until || until > now))
            {
                return Task.FromResult(new OAuthRefreshBegun(OAuthRefreshFound.Newer, null, null, row.Generation, row.Issuance, Copy(row.Access),
                    row.AccessUntil - now));
            }
            if (row.Refresh is null && !refused && row.Access is not null && (row.AccessUntil is not { } live || live > now))
            {
                return Task.FromResult(new OAuthRefreshBegun(OAuthRefreshFound.Newer, null, null, row.Generation, row.Issuance, Copy(row.Access),
                    row.AccessUntil - now));
            }
            if (row.Refresh is null)
            {
                row.State = "spent";
                (row.Access, row.AccessUntil) = (null, null);
                return Answer(OAuthRefreshFound.Spent, row.Generation, row.Issuance);
            }
            row.State = "refreshing";
            (row.Claim, row.ClaimedUntil, row.EndedClaim) = (Guid.NewGuid(), now + lease, null);
            return Task.FromResult(new OAuthRefreshBegun(OAuthRefreshFound.Claimed, row.Claim, Copy(row.Refresh), row.Generation, row.Issuance, null, null));
        }
    }

    public Task<OAuthRefreshEnd> EndRefreshAsync(OAuthGrantKey key, Guid claim, long generation, OAuthRefreshOutcome outcome, OAuthSealedTokens? tokens,
        OperationContext call, CancellationToken ct)
    {
        var arrived = time.GetUtcNow();
        lock (_lock)
        {
            if (!_grants.TryGetValue(Of(key, call), out var row))
            {
                return Task.FromResult(OAuthRefreshEnd.Changed);
            }
            if (row.EndedClaim == claim)
            {
                return Task.FromResult(OAuthRefreshEnd.Kept);
            }
            if (row.Generation != generation)
            {
                return Task.FromResult(OAuthRefreshEnd.Changed);
            }
            if (row.Claim != claim || row.State != "refreshing" || row.ClaimedUntil <= time.GetUtcNow())
            {
                return Task.FromResult(OAuthRefreshEnd.Lapsed);
            }
            switch (outcome)
            {
                case OAuthRefreshOutcome.Refreshed:
                    row.State = "connected";
                    row.Issuance++;
                    (row.Access, row.AccessUntil) = (Copy(tokens?.Access), Until(tokens, arrived));
                    row.Refresh = Copy(tokens?.Refresh) ?? row.Refresh;
                    break;
                case OAuthRefreshOutcome.Unsent:
                    row.State = "connected";
                    break;
                default:
                    row.State = "spent";
                    (row.Access, row.AccessUntil, row.Refresh) = (null, null, null);
                    break;
            }
            (row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, claim);
            return Task.FromResult(OAuthRefreshEnd.Kept);
        }
    }

    public Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        lock (_lock)
        {
            var row = Kept(key, call);
            row.Consent++;
            row.Generation = row.Consent;
            row.Pending = null;
            row.State = "none";
            (row.Access, row.AccessUntil, row.Refresh, row.Claim, row.ClaimedUntil, row.EndedClaim) = (null, null, null, null, null, null);
        }
        return Task.CompletedTask;
    }

    private static Task<OAuthRefreshBegun> Answer(OAuthRefreshFound found, long generation, long issuance) =>
        Task.FromResult(new OAuthRefreshBegun(found, null, null, generation, issuance, null, null));

    private Row Kept(OAuthGrantKey key, OperationContext call)
    {
        var at = Of(key, call);
        if (!_grants.TryGetValue(at, out var row))
        {
            _grants[at] = row = new Row();
        }
        return row;
    }

    private static (string, string, string) Of(OAuthGrantKey key, OperationContext call) => (call.Scope.Key ?? "", key.Provider, key.Connection);

    private static string Effective(Row row, DateTimeOffset now) => row.State == "refreshing" && row.ClaimedUntil <= now ? "spent" : row.State;

    private static DateTimeOffset? Until(OAuthSealedTokens? tokens, DateTimeOffset arrived) =>
        tokens?.Access is not null && tokens.AccessLeft() is { } left ? arrived + left : null;

    private static OAuthGrantState State(string state) => state switch
    {
        "connected" => OAuthGrantState.Connected,
        "refreshing" => OAuthGrantState.Refreshing,
        "spent" => OAuthGrantState.Spent,
        _ => OAuthGrantState.None,
    };

    /// <summary>What's kept is its own bytes, never a caller's.</summary>
    private static byte[]? Copy(byte[]? bytes) => bytes?.ToArray();

    private sealed class Row
    {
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

    public bool Durable => ledger.Durable;

    public Task<OAuthGrantRow?> ReadAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.ReadAsync(key, call, ct);

    public Task<long?> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct) =>
        ledger.BeginConsentAsync(key, codeDigest, call, ct);

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct)
    {
        Record(tokens);
        return Faulted(() => ledger.EndConsentAsync(key, turn, tokens, call, ct));
    }

    public async Task<OAuthRefreshBegun> BeginRefreshAsync(OAuthGrantKey key, long generation, long issuance, TimeSpan lease, bool refused, OperationContext call,
        CancellationToken ct)
    {
        var begun = await ledger.BeginRefreshAsync(key, generation, issuance, lease, refused, call, ct);
        if (begun.Found == OAuthRefreshFound.Claimed)
        {
            Interlocked.Increment(ref _claims);
        }
        return begun;
    }

    public Task<OAuthRefreshEnd> EndRefreshAsync(OAuthGrantKey key, Guid claim, long generation, OAuthRefreshOutcome outcome, OAuthSealedTokens? tokens,
        OperationContext call, CancellationToken ct)
    {
        Record(tokens);
        return Faulted(() => ledger.EndRefreshAsync(key, claim, generation, outcome, tokens, call, ct));
    }

    public Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.DisconnectAsync(key, call, ct);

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
        FailEnd = Fault.None;
        if (fault != Fault.None && AsItFails is { } meanwhile)
        {
            AsItFails = null;
            await meanwhile();
        }
        if (fault == Fault.BeforeCommit)
        {
            throw new IOException("The store's connection broke before the end committed.");
        }
        await Task.Delay(DelayEnd);
        Interlocked.Increment(ref _ends);
        var ended = await end();
        if (fault == Fault.AnswerLost)
        {
            throw new IOException("The store's connection broke after the end committed.");
        }
        return ended;
    }

    internal enum Fault
    {
        None,
        BeforeCommit,
        AnswerLost,
    }
}

/// <summary>
/// What every grant ledger Levee ships holds, checked through <see cref="OAuthGrants"/> as a send uses it, on two nodes over
/// one store: run against the in-memory ledger and Postgres's. It throws, naming the guarantee, at the first one broken.
/// Each run uses tenants and rows of its own, so it's run against a store in use.
/// </summary>
internal static class OAuthGrantConformance
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    public static async Task CheckAsync(IOAuthGrantNode node, IOAuthGrantNode other, CancellationToken ct)
    {
        var run = new Run(node, other);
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
        run.Sealed();
    }

    internal static OperationContext Call(Principal principal, WorkScope scope)
    {
        var descriptor = new OperationDescriptor<IOperation<Unit>, Unit>("oauth.conformance", "A grant ledger's conformance.", "test", Effects.Write | Effects.External,
            Idempotency.Idempotent, platform: scope.Platform, @internal: true, metadata: [], errors: [], callerScoped: false, unscoped: scope.Unscoped,
            resultNullable: false, scope.Parent is null ? ScopeLevel.Partition : ScopeLevel.Parent);
        return new OperationContext(principal, descriptor, scope, DateTimeOffset.UtcNow);
    }

    private sealed class Run
    {
        /// <summary>The claim a refresh made: one that didn't is a guarantee broken.</summary>
        private static OAuthRefreshClaim Claim(OAuthRefresh found) =>
            (found as OAuthRefresh.Claimed)?.Claim ?? throw new InvalidOperationException($"A refresh expected to claim was found {found}.");

        private static bool Kept(OAuthRefreshEnd end) => end == OAuthRefreshEnd.Kept;

        private readonly (IOAuthGrantNode Node, RecordingLedger Ledger, OAuthGrants Grants)[] _nodes;
        private readonly List<string> _plain = [];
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

        private OAuthGrants A => _nodes[0].Grants;

        private OAuthGrants B => _nodes[1].Grants;

        private WorkScope Tenant(string name) => new($"{name}-{_id}", ReadOnly: false);

        private static OAuthGrantKey Key(string provider = "conformance") =>
            OAuthGrantKey.Of(provider, new OAuthConnectionRow("levee", "public", "connections", Guid.CreateVersion7(), Guid.CreateVersion7()));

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

        private Task<T> On<T>(int node, WorkScope scope, Func<OAuthGrants, OperationContext, Task<T>> step, CancellationToken ct, bool rollBack = false) =>
            _nodes[node].Node.InAsync(scope, call => step(_nodes[node].Grants, call), ct, rollBack);

        private Task<OAuthGrantRead> ReadAsync(int node, WorkScope scope, OAuthGrantKey key, CancellationToken ct) =>
            On(node, scope, (g, call) => g.ReadAsync(key, call, ct), ct);

        /// <summary>A connection consented to on node 0: its grant as read after.</summary>
        private async Task<OAuthGrantRead> ConnectAsync(WorkScope scope, OAuthGrantKey key, string name, CancellationToken ct, TimeSpan? lifetime = null)
        {
            var turn = await On(0, scope, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            Hold(turn is not null, "a code not seen before takes a consent's turn", key);
            Hold(await On(0, scope, (g, call) => g.EndConsentAsync(key, turn!.Value, Issued(name, lifetime), call), ct), "a consent's end under its pending turn is kept", key);
            return await ReadAsync(0, scope, key, ct);
        }

        public async Task KeysApartAsync(CancellationToken ct)
        {
            var (tenant, another) = (Tenant("t"), Tenant("u"));
            var key = Key();
            var connected = await ConnectAsync(tenant, key, "apart", ct);
            Hold(connected is { State: OAuthGrantState.Connected, Opened: SealedOutcome.Opened } && connected.Access?.Value == $"access-apart-{_id}",
                "a consent's access token is read back as it was issued", key);
            Hold((await ReadAsync(1, tenant, key, ct)).Access?.Value == connected.Access!.Value, "another node reads the grant one kept", key);
            Hold((await ReadAsync(1, another, key, ct)).State == OAuthGrantState.None, "another scope reads none of a scope's grant", key);
            var otherProvider = OAuthGrantKey.Of("conformance-other", key.Row);
            Hold((await ReadAsync(1, tenant, otherProvider, ct)).State == OAuthGrantState.None, "another provider reads none of a provider's grant", key);
            var otherRow = OAuthGrantKey.Of(key.Provider, key.Row with { Key = Guid.CreateVersion7() });
            Hold((await ReadAsync(1, tenant, otherRow, ct)).State == OAuthGrantState.None, "another row reads none of a row's grant", key);
            Hold((await ReadAsync(1, new WorkScope(null, ReadOnly: false) { Unscoped = true }, key, ct)).State == OAuthGrantState.None,
                "an unscoped operation reads none of a scope's grant", key);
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
                return await On(n, tenant, (g, call) => g.BeginConsentAsync(key, code, call, ct), ct);
            }, ct)).ToList();
            gate.SetResult();
            var turns = await Task.WhenAll(both);
            Hold(turns.Count(t => t is not null) == 1, $"a code delivered to two nodes at once takes one turn, not {turns.Count(t => t is not null)}", key);
            Hold(await On(1, tenant, (g, call) => g.BeginConsentAsync(key, code, call, ct), ct) is null, "a code delivered again takes no turn", key);
            Hold(await On(0, Tenant("d"), (g, call) => g.BeginConsentAsync(Key(), code, call, ct), ct) is null, "a code recorded in one scope takes no turn in another", key);
        }

        public async Task ConsentFencedAsync(CancellationToken ct)
        {
            var tenant = Tenant("f");
            var key = Key();
            var first = await On(0, tenant, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            var second = await On(1, tenant, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            Hold(!await On(0, tenant, (g, call) => g.EndConsentAsync(key, first!.Value, Issued("first"), call), ct), "a consent's end after a newer consent's turn writes nothing", key);
            Hold((await ReadAsync(0, tenant, key, ct)).State == OAuthGrantState.None, "a first consent under way reads as none", key);
            Hold(await On(1, tenant, (g, call) => g.EndConsentAsync(key, second!.Value, Issued("second"), call), ct), "the newest consent's end is kept", key);
            var connected = await ReadAsync(0, tenant, key, ct);
            Hold(connected.Generation == second!.Value && connected.Access?.Value == $"access-second-{_id}", "a consent's end is the generation of its turn", key);

            // Its answer lost, the end sent again after a refresh rotated the grant: acknowledged, nothing written again.
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(connected, Lease, call, ct), ct);
            Hold(Kept(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("rotated"), call), ct)), "a refresh under its claim is kept", key);
            Hold(await On(1, tenant, (g, call) => g.EndConsentAsync(key, second.Value, Issued("replayed"), call), ct), "a consent's end sent again is acknowledged", key);
            Hold((await ReadAsync(1, tenant, key, ct)).Access?.Value == $"access-rotated-{_id}", "a consent's end sent again writes nothing over a later refresh", key);

            var reconnect = await On(0, tenant, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            Hold((await ReadAsync(1, tenant, key, ct)).Access?.Value == $"access-rotated-{_id}", "a reconnect under way reads the grant it would replace", key);
            await On(1, tenant, async (g, call) => { await g.DisconnectAsync(key, call, ct); return 0; }, ct);
            Hold(!await On(0, tenant, (g, call) => g.EndConsentAsync(key, reconnect!.Value, Issued("late"), call), ct), "a consent's end after a disconnect writes nothing", key);
            var gone = await ReadAsync(0, tenant, key, ct);
            Hold(gone.State == OAuthGrantState.None && gone.Generation > connected.Generation, "a disconnect reads as none, at a generation past the grant's", key);
        }

        public async Task RefreshClaimedOnceAsync(CancellationToken ct)
        {
            var tenant = Tenant("r");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "r0", ct);
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            Hold((claimed as OAuthRefresh.Claimed)?.Claim.Refresh.Value == $"refresh-r0-{_id}", "a claim hands out the refresh token the consent kept", key);
            Hold((await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct)) is OAuthRefresh.InFlight,
                "a refresh claimed on one node is in flight on another, committed before its exchange", key);
            var during = await ReadAsync(1, tenant, key, ct);
            Hold(during.State == OAuthGrantState.Refreshing && during.Access?.Value == read.Access!.Value, "a refresh under way reads the access token it replaces", key);
            Hold(Kept(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("r1"), call), ct)), "a refresh's end under its claim is kept", key);
            Hold(Kept(await On(1, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("r1-again"), call), ct)),
                "a refresh's end sent again under its claim is acknowledged", key);
            var after = await ReadAsync(1, tenant, key, ct);
            Hold(after.Issuance == read.Issuance + 1 && after.Access?.Value == $"access-r1-{_id}", "a refresh's end is one issuance, applied once", key);
            var next = await On(1, tenant, (g, call) => g.BeginRefreshAsync(after, Lease, call, ct), ct);
            Hold((next as OAuthRefresh.Claimed)?.Claim.Refresh.Value == $"refresh-r1-{_id}", "the next claim hands out the refresh token the vendor rotated to", key);
            Hold(Kept(await On(1, tenant, (g, call) => g.EndRefreshAsync(Claim(next), OAuthRefreshOutcome.Refreshed,
                Issued("r2") with { Refresh = null }, call), ct)), "a refresh the vendor didn't rotate is kept", key);
            var unrotated = await ReadAsync(0, tenant, key, ct);
            var kept = await On(0, tenant, (g, call) => g.BeginRefreshAsync(unrotated, Lease, call, ct), ct);
            Hold((kept as OAuthRefresh.Claimed)?.Claim.Refresh.Value == $"refresh-r1-{_id}", "a refresh token the vendor didn't rotate is kept as it was", key);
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
                return await On(n % 2, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            }, ct)).ToList();
            gate.SetResult();
            var found = await Task.WhenAll(all);
            var claims = found.Count(f => f is OAuthRefresh.Claimed);
            Hold(claims == 1 && _nodes.Sum(n => n.Ledger.Claims) - before == 1, $"eight refreshes of one issuance at once, on two nodes, make one claim, not {claims}", key);
            Hold(found.All(f => f is OAuthRefresh.Claimed or OAuthRefresh.InFlight), "the rest find it in flight", key);
        }

        public async Task LeaseRanOutAsync(CancellationToken ct)
        {
            var tenant = Tenant("l");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "l0", ct);
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, TimeSpan.FromMilliseconds(300), call, ct), ct);
            await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            Hold(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("l1"), call), ct) == OAuthRefreshEnd.Lapsed,
                "a refresh whose lease ran out writes nothing, and says its consent stands", key);
            var after = await ReadAsync(1, tenant, key, ct);
            Hold(after.State == OAuthGrantState.Spent && after.Access is null, "a claim whose lease ran out reads as spent", key);
            Hold((await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct)) is OAuthRefresh.Spent,
                "a spent refresh token is never handed out again", key);
            Hold((await ReadAsync(0, tenant, key, ct)).State == OAuthGrantState.Spent, "a spent grant stays spent", key);
        }

        public async Task SpentAndUnsentAsync(CancellationToken ct)
        {
            var tenant = Tenant("s");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "s0", ct);
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            Hold(Kept(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Unsent, null, call), ct)), "a refresh that sent nothing ends", key);
            var again = await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            Hold((again as OAuthRefresh.Claimed)?.Claim.Refresh.Value == $"refresh-s0-{_id}", "a refresh token that was never sent is the next claim's", key);
            Hold(Kept(await On(1, tenant, (g, call) => g.EndRefreshAsync(Claim(again), OAuthRefreshOutcome.Spent, null, call), ct)), "a refresh that may have reached the vendor ends spent", key);
            Hold((await ReadAsync(0, tenant, key, ct)) is { State: OAuthGrantState.Spent, Access: null }, "a spent grant reads as spent, with no token", key);
            Hold((await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct)) is OAuthRefresh.Spent,
                "a spent refresh token is never handed out again", key);
            var reconnected = await ConnectAsync(tenant, key, "s1", ct);
            Hold(reconnected.State == OAuthGrantState.Connected, "a new consent connects a spent grant", key);
        }

        public async Task NewerIssuanceAsync(CancellationToken ct)
        {
            var tenant = Tenant("n");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "n0", ct);
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("n1"), call), ct);
            var newer = await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            Hold(newer is OAuthRefresh.Newer { Read.Access.Value: var newerAccess } && newerAccess == $"access-n1-{_id}", "a refresh of an issuance since replaced is handed the newer", key);

            // The newer one has ended: refreshed as the caller's own would be, or found as it stands.
            var ended = Key();
            var stale = await ConnectAsync(tenant, ended, "e0", ct);
            var first = await On(0, tenant, (g, call) => g.BeginRefreshAsync(stale, Lease, call, ct), ct);
            await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(first), OAuthRefreshOutcome.Refreshed, Issued("e1", TimeSpan.FromMilliseconds(400)), call), ct);
            await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            var second = await On(1, tenant, (g, call) => g.BeginRefreshAsync(stale, Lease, call, ct), ct);
            Hold((second as OAuthRefresh.Claimed)?.Claim.Refresh.Value == $"refresh-e1-{_id}", "a refresh of a replaced issuance whose replacement has ended claims", ended);
            Hold((await On(0, tenant, (g, call) => g.BeginRefreshAsync(stale, Lease, call, ct), ct)) is OAuthRefresh.InFlight,
                "a refresh of a replaced issuance finds its replacement's refresh in flight", ended);
            await On(1, tenant, (g, call) => g.EndRefreshAsync(Claim(second), OAuthRefreshOutcome.Spent, null, call), ct);
            Hold((await On(0, tenant, (g, call) => g.BeginRefreshAsync(stale, Lease, call, ct), ct)) is OAuthRefresh.Spent,
                "a refresh of a replaced issuance finds its replacement spent", ended);

            // Refused, then let go unsent by another: the refused token is never handed back as newer.
            var refused = Key();
            var held = await ConnectAsync(tenant, refused, "x0", ct);
            var let = await On(0, tenant, (g, call) => g.BeginRefreshAsync(held, Lease, call, ct), ct);
            await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(let), OAuthRefreshOutcome.Unsent, null, call), ct);
            Hold((await On(1, tenant, (g, call) => g.BeginRefreshAsync(held, Lease, call, ct), ct)) is OAuthRefresh.Claimed,
                "a refresh after another's let go unsent claims, never the refused token back", refused);
        }

        public async Task ConsentChangedAsync(CancellationToken ct)
        {
            var tenant = Tenant("g");
            var key = Key();
            var read = await ConnectAsync(tenant, key, "g0", ct);
            var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            var reconnected = await ConnectAsync(tenant, key, "g1", ct);
            Hold(reconnected.Generation > read.Generation, "a reconnect is a generation past the one it replaces", key);
            Hold(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued("g-late"), call), ct) == OAuthRefreshEnd.Changed,
                "a refresh claimed before a reconnect writes nothing after it, and says the consent changed", key);
            Hold((await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct)) is OAuthRefresh.Changed,
                "a refresh of a grant read before a reconnect finds the consent changed", key);
            Hold((await ReadAsync(1, tenant, key, ct)).Access?.Value == $"access-g1-{_id}", "a reconnect's grant is the one read after it", key);
        }

        public async Task RecoveredWritesAsync(CancellationToken ct)
        {
            var tenant = Tenant("w");
            foreach (var fault in new[] { RecordingLedger.Fault.BeforeCommit, RecordingLedger.Fault.AnswerLost })
            {
                var key = Key();
                var read = await ConnectAsync(tenant, key, $"w{fault}", ct);
                var claimed = await On(0, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
                _nodes[0].Ledger.FailEnd = fault;
                Hold(Kept(await On(0, tenant, (g, call) => g.EndRefreshAsync(Claim(claimed), OAuthRefreshOutcome.Refreshed, Issued($"w{fault}1"), call), ct)),
                    $"a refresh's end that failed ({fault}) is kept by its second write under the same claim", key);
                var after = await ReadAsync(1, tenant, key, ct);
                Hold(after.Issuance == read.Issuance + 1 && after.Access?.Value == $"access-w{fault}1-{_id}", $"a refresh's end recovered ({fault}) is applied once", key);
            }

            // Disconnected by its own unit between a failed attempt and the next: no second attempt, which would wait on that unit's lock.
            var disconnected = Key();
            var held = await ConnectAsync(tenant, disconnected, "wd", ct);
            var claim = await On(0, tenant, (g, call) => g.BeginRefreshAsync(held, Lease, call, ct), ct);
            var ends = _nodes[0].Ledger.Ends;
            var kept = await On(0, tenant, async (g, call) =>
            {
                _nodes[0].Ledger.FailEnd = RecordingLedger.Fault.BeforeCommit;
                _nodes[0].Ledger.AsItFails = () => g.DisconnectAsync(disconnected, call, ct);
                return await g.EndRefreshAsync(Claim(claim), OAuthRefreshOutcome.Refreshed, Issued("wd1"), call).WaitAsync(TimeSpan.FromSeconds(10), ct);
            }, ct, rollBack: true);
            Hold(kept == OAuthRefreshEnd.Changed && _nodes[0].Ledger.Ends == ends, "a refresh's end isn't tried again once its own unit disconnected the grant", disconnected);
        }

        public async Task LifetimeKeptAsync(CancellationToken ct)
        {
            var tenant = Tenant("t");
            var key = Key();
            var turn = await On(0, tenant, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            // Answered a second ago with a second's life: none of it is left by the write.
            var issued = Issued("ended", TimeSpan.FromSeconds(1)) with { AnsweredAt = TimeProvider.System.GetTimestamp() - TimeProvider.System.TimestampFrequency };
            await On(0, tenant, (g, call) => g.EndConsentAsync(key, turn!.Value, issued, call), ct);
            var read = await ReadAsync(1, tenant, key, ct);
            Hold(read is { State: OAuthGrantState.Connected, Access: null }, "an access token whose life ran out before its write is kept as none", key);
            // Its write held up reaching the store (a pool's wait) past the token's end: kept as ended, not given its life again.
            var delayed = Key();
            var delayedTurn = await On(0, tenant, (g, call) => g.BeginConsentAsync(delayed, Code(), call, ct), ct);
            _nodes[0].Ledger.DelayEnd = TimeSpan.FromMilliseconds(1500);
            try
            {
                await On(0, tenant, (g, call) => g.EndConsentAsync(delayed, delayedTurn!.Value, Issued("delayed", TimeSpan.FromSeconds(1)), call), ct);
            }
            finally
            {
                _nodes[0].Ledger.DelayEnd = TimeSpan.Zero;
            }
            Hold(!(await ReadAsync(1, tenant, delayed, ct)).Usable(TimeProvider.System, TimeSpan.Zero),
                "an access token's life is counted to when its write reaches the store, not when it was sealed", delayed);
            var lived = Key();
            var fresh = await ConnectAsync(tenant, lived, "lived", ct, TimeSpan.FromMinutes(10));
            Hold(fresh.AccessFor is { } left && left <= TimeSpan.FromMinutes(10) && left > TimeSpan.FromMinutes(9) && fresh.Usable(TimeProvider.System, TimeSpan.FromMinutes(1)),
                "an access token is read with what's left of its life", lived);
        }

        /// <summary>
        /// A consent the vendor issued no refresh token for: handed back while it lives by the store's clock, whatever the caller
        /// judged; retired on every node once it's ended or refused, and a newer consent's isn't.
        /// </summary>
        public async Task AccessOnlyAsync(CancellationToken ct)
        {
            var tenant = Tenant("o");
            var key = Key();
            var turn = await On(0, tenant, (g, call) => g.BeginConsentAsync(key, Code(), call, ct), ct);
            await On(0, tenant, (g, call) => g.EndConsentAsync(key, turn!.Value, Issued("only", TimeSpan.FromMinutes(10), refresh: false), call), ct);
            var read = await ReadAsync(0, tenant, key, ct);
            Hold(read is { Refreshable: false }, "a grant with no refresh token reads as one that can't be renewed", key);
            var live = await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct), ct);
            Hold(live is OAuthRefresh.Newer { Read: { Refreshable: false, Access.Value: var only } } && only == $"access-only-{_id}",
                "a grant with nothing to renew it is handed back while it lives, not retired", key);
            var refused = await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct, refused: true), ct);
            Hold(refused is OAuthRefresh.Spent, "a grant with nothing to renew it, refused, is retired", key);
            Hold((await ReadAsync(0, tenant, key, ct)).State == OAuthGrantState.Spent, "a retired grant reads as spent on every node", key);
            var reconnected = await ConnectAsync(tenant, key, "again", ct);
            Hold((await On(1, tenant, (g, call) => g.BeginRefreshAsync(read, Lease, call, ct, refused: true), ct)) is OAuthRefresh.Changed
                && (await ReadAsync(1, tenant, key, ct)).Access?.Value == reconnected.Access?.Value, "an old consent's refusal retires nothing of a newer one", key);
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
                    await A.ReadAsync(key, Call(new SystemPrincipal("oauth-conformance"), scope), ct);
                }
                catch (InvalidOperationException e) when (e.Message.Contains("OAuth grant", StringComparison.Ordinal))
                {
                    refused = true;
                }
                Hold(refused, $"{what} reaches no grant", key);
            }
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
                (OAuthGrants.Purposes(key, $"u-{_id}", 1, OAuthGrants.Part.Refresh), "scope"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of(key.Provider, key.Row with { Key = Guid.CreateVersion7() }), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "row"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of("conformance-other", key.Row), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "provider"),
                (OAuthGrants.Purposes(key, $"t-{_id}", 2, OAuthGrants.Part.Refresh), "generation"),
                (OAuthGrants.Purposes(key, $"t-{_id}", 1, OAuthGrants.Part.Access), "part"),
                (OAuthGrants.Purposes(OAuthGrantKey.Of(key.Provider, key.Row with { Database = "elsewhere" }), $"t-{_id}", 1, OAuthGrants.Part.Refresh), "database"),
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
