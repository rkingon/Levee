using Levee;

namespace Levee.Tests;

public sealed record Member(string Subject, string? Tenant, bool Admin = false) : Principal(Subject);

public sealed record Stranger(string Subject) : Principal(Subject);

/// <summary>An API key issued to one tenant: its credentials carry the scope.</summary>
public sealed record Key(string Subject, string Tenant) : Principal(Subject), IScopedPrincipal
{
    public override CredentialKind? Credential => CredentialKind.ApiKey;

    string IScopedPrincipal.ScopeKey => Tenant;
}

/// <summary>An app's agent inside a tenant: its credentials carry the scope and its holder there.</summary>
public sealed record Agent(string Subject, string Tenant, string Holder) : Principal(Subject), IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => Tenant;
}

/// <summary>A holder whose credentials carry a blank scope: inside none.</summary>
public sealed record Unbound(string Subject, string Holder) : Principal(Subject), IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => "";
}

/// <summary>A caller whose own scope can change while a call of theirs runs, granted wherever it is.</summary>
public sealed record Moving(string Subject) : Principal(Subject), IScopedPrincipal
{
    public string Tenant { get; set; } = "acme:live";

    string IScopedPrincipal.ScopeKey => Tenant;
}

/// <summary>Platform operations need an admin; a member acts only in their own tenant.</summary>
[Refuses("access.platform", "access.tenant", "access.unknown")]
internal sealed class TestAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Principal switch
    {
        SystemPrincipal or Member { Admin: true } => null,
        Member m when request.Operation.Access == "platform" => Error.Forbidden("access.platform", $"{m.Subject} isn't an admin."),
        Member m when request.Scope.Key is { } key && key != m.Tenant => Error.Forbidden("access.tenant", "Not your tenant."),
        Member => null,
        Key k when request.Scope.Key == k.Tenant => null,
        Moving or Agent or Unbound => null,
        _ => Error.Forbidden("access.unknown", "Who?"),
    });
}

/// <summary>Stands for a store's refusal (Postgres's read-only or RLS error), classified by the fake unit of work.</summary>
internal sealed class StoreRefusal(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed class Store
{
    /// <summary>A member's roles wherever a unit of work opens for one, as the store hands them; none by default.</summary>
    public string[]? Roles { get; set; }

    /// <summary>What a pin answers in full, a tenant's roles and their words included, where a test sets it; else <see cref="Roles"/> alone.</summary>
    public PinnedRoles? Pinned { get; set; }

    public List<WorkScope> Begun { get; } = [];
    public List<AuditEntry> Audited { get; } = [];
    public List<uint> Expected { get; } = [];
    public Dictionary<string, (byte[] Hash, string? Result)> Keys { get; } = [];
    public int Commits { get; set; }
    public int Disposed { get; set; }

    /// <summary>Units begun and not yet disposed: what a call holds of the store right now.</summary>
    public int Open
    {
        get
        {
            lock (this)
            {
                return Begun.Count - Disposed;
            }
        }
    }

    /// <summary>Every quota count taken.</summary>
    public int Counted;

    /// <summary>The limit each count was taken against, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<int> Limits { get; } = new();

    /// <summary>What a quota's take answers: the wait until its window ends, as one spent; null where it's counted.</summary>
    public TimeSpan? QuotaSpent { get; set; }

    /// <summary>Every quota's take refused by the store, as one it can't reach.</summary>
    public bool QuotaDown { get; set; }

    /// <summary>Every COMMIT sent and its answer lost, as a connection broken mid-COMMIT loses it.</summary>
    public bool LoseCommits { get; set; }

    /// <summary>Each partition's generation, '' every scope's, moved as Postgres's audit trigger moves it.</summary>
    public Dictionary<string, long> Generations { get; } = [];

    /// <summary>Where every transaction reads: another target is another database.</summary>
    public string Target { get; set; } = "fake";

    /// <summary>No transaction reads generations, as a role not granted their reader doesn't.</summary>
    public bool Generationless { get; set; }
}

internal sealed class FakeUnitOfWorkFactory(Store store) : IUnitOfWorkFactory
{
    public Error? Classify(Exception exception, ScopeLevel level = ScopeLevel.Partition) => exception switch
    {
        StoreRefusal r => Error.Forbidden(r.Code, "refused"),
        CommitUnconfirmedException { InnerException: { } cause } => Classify(cause, level),
        _ => null,
    };

    public Task<IUnitOfWork> BeginAsync(WorkScope scope, Principal principal, ITransactionWitness witness, CancellationToken ct, JoinRequest? join = null)
    {
        lock (store)
        {
            store.Begun.Add(scope);
        }
        witness.TransactionOpened();
        return Task.FromResult<IUnitOfWork>(new FakeUnitOfWork(store, scope, witness));
    }
}

internal sealed class FakeUnitOfWork(Store store, WorkScope scope, ITransactionWitness witness) : IUnitOfWork
{
    public PinnedRoles? Pinned => store.Pinned ?? (store.Roles is { } roles ? new(roles, [], null, [], []) : null);

    private readonly List<AuditEntry> _pending = [];

    public WorkScope Scope => scope;

    private IVersionedOperation? _named;

    private IOperation? _read;

    public void Name(IVersionedOperation operation) => _named = operation;

    public void NameRead(IOperation operation) => _read = operation;

    public void Expect()
    {
        if (_named is null && _read is null)
        {
            throw new InvalidOperationException("Held before it was named.");
        }
        if (_named is not null)
        {
            store.Expected.Add(_named.ExpectedVersion);
        }
    }

    private readonly List<(string Key, byte[] Hash, string? Result)> _claims = [];

    public Task<IdempotencyClaim> ClaimAsync(IdempotencyKey key, CancellationToken ct)
    {
        var id = $"{scope.Key}/{key.Subject}/{key.Operation}/{key.Key}";
        if (!store.Keys.TryGetValue(id, out var held))
        {
            _claims.Add((id, key.InputHash, null));
            return Task.FromResult<IdempotencyClaim>(new IdempotencyClaim.Claimed());
        }
        return Task.FromResult<IdempotencyClaim>(!held.Hash.AsSpan().SequenceEqual(key.InputHash) ? new IdempotencyClaim.Mismatch()
            : held.Result is null || !key.Replayable ? new IdempotencyClaim.Replayed()
            : new IdempotencyClaim.Kept(held.Result));
    }

    public void Keep(IdempotencyKey key, string? result)
    {
        var id = $"{scope.Key}/{key.Subject}/{key.Operation}/{key.Key}";
        var at = _claims.FindIndex(c => c.Key == id);
        _claims[at] = _claims[at] with { Result = result };
    }

    public Task SweepProcessKeysAsync(string jobs, CancellationToken ct) => Task.CompletedTask;

    public Task ExpireKeptAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<Beside> BesideAsync(CancellationToken ct) => throw new NotSupportedException("The fake store keeps nothing beside an operation.");

    public void Audit(AuditEntry entry) => _pending.Add(entry);

    public Task<ReadGeneration?> ReadGenerationAsync(CancellationToken ct) => Task.FromResult(scope.Platform || store.Generationless ? null
        : new ReadGeneration(store.Target, $"{store.Generations.GetValueOrDefault(scope.Partition ?? "")}:{store.Generations.GetValueOrDefault("")}"));

    public Task CommitAsync(CancellationToken ct)
    {
        if (store.LoseCommits)
        {
            witness.TransactionEnded(TransactionOutcome.Unknown);
            throw new CommitUnconfirmedException(new StoreRefusal(LeveeErrors.StoreUnavailable));
        }
        foreach (var (key, hash, result) in _claims)
        {
            store.Keys[key] = (hash, result);
        }
        store.Audited.AddRange(_pending);
        foreach (var audited in _pending)
        {
            var partition = new WorkScope(audited.Scope, ReadOnly: false).Partition ?? "";
            store.Generations[partition] = store.Generations.GetValueOrDefault(partition) + 1;
        }
        store.Commits++;
        witness.TransactionEnded(TransactionOutcome.Committed);
        return Task.CompletedTask;
    }

    public Task<TimeSpan?> TakeQuotaAsync(QuotaAttribute quota, int limit, string subject, byte[]? value, CancellationToken ct)
    {
        if (store.QuotaDown)
        {
            throw new StoreRefusal(LeveeErrors.StoreUnavailable);
        }
        Interlocked.Increment(ref store.Counted);
        store.Limits.Enqueue(limit);
        return Task.FromResult(store.QuotaSpent);
    }

    public ValueTask DisposeAsync()
    {
        lock (store)
        {
            store.Disposed++;
        }
        return ValueTask.CompletedTask;
    }
}

[Refuses("admission.closed")]
internal sealed class RefuseEverything : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Error?>(Error.Forbidden("admission.closed", "Closed."));
}
