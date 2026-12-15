using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A client registered in a scope, limited to the access words asked for, its secret answered once.</summary>
[Operation("identity.clients_issue", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueProbeClient(Guid Id, string Scope, IReadOnlyList<string> Access) : IOperation<IssuedProbeClient>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

public sealed record IssuedProbeClient(Guid Id, string ClientId, [property: Secret] string Secret);

internal sealed class IssueProbeClientHandler(IRegisteredClients clients) : IOperationHandler<IssueProbeClient, IssuedProbeClient>
{
    public async Task<Result<IssuedProbeClient>> HandleAsync(IssueProbeClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, operation.Access, ct);
        return issued.IsSuccess ? new IssuedProbeClient(issued.Value.Id, issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

/// <summary>A registration whose write fails after the client is issued, so it's rolled back with it.</summary>
[Operation("identity.clients_issue_then_fail", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["probe.failed"])]
public sealed record IssueProbeClientThenFail(Guid Id, string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueProbeClientThenFailHandler(IRegisteredClients clients) : IOperationHandler<IssueProbeClientThenFail, string>
{
    public async Task<Result<string>> HandleAsync(IssueProbeClientThenFail operation, OperationContext context, CancellationToken ct)
    {
        await clients.IssueAsync(operation.Id, ["integration"], ct);
        return Error.Conflict("probe.failed", "The rest of the write failed.");
    }
}

[Operation("identity.clients_revoke", "keys", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeProbeClient(Guid Id, string Scope) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class RevokeProbeClientHandler(IRegisteredClients clients) : IOperationHandler<RevokeProbeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeProbeClient operation, OperationContext context, CancellationToken ct) =>
        await clients.RevokeAsync(operation.Id, ct);
}

[Operation("identity.clients_list", "keys")]
public sealed record ListProbeClients(string Scope) : IOperation<IReadOnlyList<ProbeClient>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

public enum ProbeClientState
{
    Pending,
    Active,
    Revoked,
    AwaitingHandOver,
}

public sealed record ProbeClient(string ClientId, ProbeClientState State, DateTimeOffset? ActivatedAt);

internal sealed class ListProbeClientsHandler(IRegisteredClients clients) : IOperationHandler<ListProbeClients, IReadOnlyList<ProbeClient>>
{
    public async Task<Result<IReadOnlyList<ProbeClient>>> HandleAsync(ListProbeClients operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProbeClient>>.Success([.. (await clients.ListAsync(ct)).Select(c => new ProbeClient(c.ClientId, (ProbeClientState)c.State, c.ActivatedAt))]);
}

/// <summary>A scope's read that tries to register a client, which commits nothing.</summary>
[Operation("identity.clients_issue_from_read", "keys")]
public sealed record IssueClientFromRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueClientFromReadHandler(IRegisteredClients clients) : IOperationHandler<IssueClientFromRead, string>
{
    public Task<Result<string>> HandleAsync(IssueClientFromRead operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => clients.IssueAsync(Guid.CreateVersion7(), ["keys"], ct));
}

/// <summary>A scope's operation declaring only a vendor's effect that tries to register a client: writable, and declaring no write.</summary>
[Operation("identity.clients_issue_outside", "keys", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record IssueClientOutside(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class IssueClientOutsideHandler(IRegisteredClients clients) : IOperationHandler<IssueClientOutside, string>
{
    public Task<Result<string>> HandleAsync(IssueClientOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => clients.IssueAsync(Guid.CreateVersion7(), ["keys"], ct));
}

/// <summary>A write in no scope that tries to register a client, which is a scope's.</summary>
[Operation("identity.clients_issue_unscoped", "keys", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueClientUnscoped : IOperation<string>;

internal sealed class IssueClientUnscopedHandler(IRegisteredClients clients) : IOperationHandler<IssueClientUnscoped, string>
{
    public Task<Result<string>> HandleAsync(IssueClientUnscoped operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => clients.IssueAsync(Guid.CreateVersion7(), ["keys"], ct));
}

/// <summary>A [Cached] read that lists the scope's clients, whose activation no write's generation covers.</summary>
[Operation("identity.clients_list_cached", "keys")]
[Cached(Seconds = 60)]
public sealed record ListClientsCached(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListClientsCachedHandler(IRegisteredClients clients) : IOperationHandler<ListClientsCached, string>
{
    public Task<Result<string>> HandleAsync(ListClientsCached operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => clients.ListAsync(ct));
}

/// <summary>What the admission probe was asked, scopes whose answer fails once, and clients revoked as they're admitted.</summary>
internal static class Admitting
{
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Asked = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> FailingOnce = new();

    /// <summary>Client id → the owner's connection string that revokes it before the admission answers, as a racing revoke would.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> RevokedWhileAdmitting = new();
}

/// <summary>
/// The app's admission: a partition the app suspended (its own isolated <c>standing</c> table, read as the app's role in the
/// client's scope) is issued no token, and no partition's <c>test</c> mode is served.
/// </summary>
[Operation("identity.admit_client", "sign-in", Internal = true, Errors = ["probe.unavailable"])]
public sealed record AdmitProbeClient(string Scope, string Client) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class AdmitProbeClientHandler(Sample.Adapters.SampleDbContext db) : IOperationHandler<AdmitProbeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(AdmitProbeClient operation, OperationContext context, CancellationToken ct)
    {
        Admitting.Asked.Enqueue($"{operation.Client}@{context.Scope.Key}");
        if (Admitting.FailingOnce.TryRemove(operation.Scope, out _))
        {
            return Error.Unavailable("probe.unavailable", "The standing couldn't be read.");
        }
        if (Admitting.RevokedWhileAdmitting.TryRemove(operation.Client, out var owner))
        {
            await using var connection = new Npgsql.NpgsqlConnection(owner);
            await connection.OpenAsync(ct);
            await using var revoke = new Npgsql.NpgsqlCommand($"update levee_registered_client set revoked_at = now() where client_id = '{operation.Client}'", connection);
            await revoke.ExecuteNonQueryAsync(ct);
        }
        var suspended = await db.Database.SqlQuery<int>($"select count(*)::int as \"Value\" from standing where suspended").SingleAsync(ct);
        return suspended == 0 && !operation.Scope.EndsWith(":test", StringComparison.Ordinal);
    }
}

/// <summary>An admission that writes, which sign-in refuses as the Host starts: it's asked for every token.</summary>
[Operation("identity.admit_by_writing", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AdmitByWriting(string Scope) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class AdmitByWritingHandler : IOperationHandler<AdmitByWriting, bool>
{
    public Task<Result<bool>> HandleAsync(AdmitByWriting operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<bool>>(true);
}

/// <summary>A tenant's stream that says one thing and stays open: only its caller's credential ends it.</summary>
[Operation("identity.tenant_watch", "integration")]
public sealed record WatchTenant(string Scope) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class WatchTenantHandler : ISubscriptionHandler<WatchTenant, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchTenant subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return 1;
        await Task.Delay(Timeout.Infinite, ct);
    }
}
