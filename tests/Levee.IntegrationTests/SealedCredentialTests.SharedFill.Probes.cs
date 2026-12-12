using Microsoft.Extensions.DependencyInjection;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>Where a meter account the platform's write connects is kept: shared across scopes, the platform's alone, or a partition's to read.</summary>
public enum PlatformTable
{
    Shared,
    PlatformOnly,
    PartitionReadOnly,
}

[Operation("probe.platform_meter_connect", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record ConnectPlatformMeter(Guid Id, PlatformTable Table, string Account, [property: Secret] string Key, string? Tenant = null) : IOperation<Unit>;

internal sealed class ConnectPlatformMeterHandler(IConnections db) : IOperationHandler<ConnectPlatformMeter, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectPlatformMeter operation, OperationContext context, CancellationToken ct)
    {
        var key = new MeterKey(operation.Account, operation.Key);
        db.Add(operation.Table switch
        {
            PlatformTable.Shared => PlatformMeterConnection.Connect(operation.Id, key),
            PlatformTable.PlatformOnly => LockedMeterConnection.Connect(operation.Id, key),
            _ => KeptMeterConnection.Connect(operation.Id, operation.Tenant!, key),
        });
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

[Operation("probe.platform_ledger_connect", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record ConnectPlatformLedger(Guid Id, string ClientId, [property: Secret] string Secret) : IOperation<Unit>;

internal sealed class ConnectPlatformLedgerHandler(IConnections db) : IOperationHandler<ConnectPlatformLedger, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectPlatformLedger operation, OperationContext context, CancellationToken ct)
    {
        db.Add(PlatformLedgerConnection.Connect(operation.Id, new LedgerClient(operation.ClientId, operation.Secret)));
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

/// <summary>Whose meter account a read kept for everyone is sent with, and how it's had.</summary>
public enum SharedRateVia
{
    /// <summary>The platform's, loaded by the fill itself.</summary>
    Platform,

    /// <summary>The platform's, loaded and sent by a platform read the fill sends.</summary>
    NestedPlatform,

    /// <summary>A tenant's, loaded and sent by a platform read the fill sends, which reaches every tenant's rows.</summary>
    NestedTenant,

    /// <summary>One on a table only the platform reaches, loaded and sent by a platform read the fill sends.</summary>
    NestedPlatformOnly,

    /// <summary>One the platform writes for a partition to read, loaded and sent by a platform read the fill sends.</summary>
    NestedPartitionReadOnly,

    /// <summary>A tenant's own OAuth client, loaded by a platform read the fill sends, which would have its token.</summary>
    NestedTenantClient,

    /// <summary>The platform's, handed back by an exchange of the app's.</summary>
    Exchanged,

    /// <summary>A tenant's, handed back by an exchange of the app's in a platform read the fill sends.</summary>
    NestedExchangedTenant,

    /// <summary>The platform's own OAuth client, loaded by the fill itself, its token exchanged by Levee.</summary>
    PlatformClient,

    /// <summary>The platform's own OAuth client, loaded and sent by a platform read the fill sends.</summary>
    NestedPlatformClient,

    /// <summary>The platform's, loaded and sent by a member's read of their partition the fill sends, on the fill's database.</summary>
    NestedMember,

    /// <summary>The platform's, loaded and sent by a read held to the partition's parent the fill sends, on the fill's database.</summary>
    NestedHeld,

    /// <summary>As <see cref="NestedMember"/>, its read on another database than the fill's.</summary>
    NestedMemberElsewhere,

    /// <summary>As <see cref="NestedHeld"/>, its read on another database than the fill's.</summary>
    NestedHeldElsewhere,

    /// <summary>As <see cref="NestedHeldElsewhere"/>, sent by a platform read the fill sends on that other database.</summary>
    NestedHeldThroughPlatformElsewhere,

    /// <summary>The platform's, loaded by the fill itself, after an admission of it sent a platform read of its own.</summary>
    Admitted,
}

/// <summary>A meter rate every tenant asks alike, kept for all of them: what's sent for it is every tenant's answer.</summary>
[Operation("probe.meter_rate_shared", "system", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
/// <param name="Tenant">The partition a member's or a held read is of, where the fill sends one; its parent is <see cref="PinnedFill.Organization"/>.</param>
public sealed record ReadSharedRate(string Point, Guid Connection, SharedRateVia Via, string? Tenant = null) : IOperation<decimal>;

[Operation("probe.meter_read_as_platform", "system", Platform = true)]
public sealed record ReadMeterAsPlatform(string Point, Guid Connection, SharedRateVia Via, string? Tenant = null) : IOperation<decimal>;

internal sealed class ReadSharedRateHandler(IConnections db, MeteredApi meter, TenantLedgerApi ledger, Dispatcher dispatcher) : IOperationHandler<ReadSharedRate, decimal>
{
    private static int _exchanged;

    public static int Exchanged => _exchanged;

    public static void Exchange() => Interlocked.Increment(ref _exchanged);

    /// <summary>The isolation the last fill read at.</summary>
    public static string? Isolation { get; private set; }

    public async Task<Result<decimal>> HandleAsync(ReadSharedRate operation, OperationContext context, CancellationToken ct)
    {
        await LockWaits.AtAsync(db, operation.Point, sent: false, ct);
        switch (operation.Via)
        {
            case SharedRateVia.Platform or SharedRateVia.Admitted:
                Isolation = await db.IsolationAsync(ct);
                var key = (await db.PlatformMeters.SingleAsync(c => c.Id == operation.Connection, ct)).Key;
                return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(key), ct)).Map(r => r.Value);
            case SharedRateVia.Exchanged:
                var held = (await db.PlatformMeters.SingleAsync(c => c.Id == operation.Connection, ct)).Key;
                return (await meter.ReadExchangedAsync(operation.Point, (_, _) =>
                {
                    Exchange();
                    return Task.FromResult(Result<ProviderCredential>.Success(MeteredCredential.Of(held)));
                }, ct))
                    .Map(r => r.Value);
            case SharedRateVia.PlatformClient:
                var client = (await db.PlatformLedgers.SingleAsync(c => c.Id == operation.Connection, ct)).Client;
                return (await ledger.StatementAsync(ProviderCredential.ClientCredentials(client), ct)).Map(b => b.Balance);
            case SharedRateVia.NestedMember or SharedRateVia.NestedHeld or SharedRateVia.NestedMemberElsewhere or SharedRateVia.NestedHeldElsewhere:
                using (ConnectionRoute.To(operation.Via is SharedRateVia.NestedMemberElsewhere or SharedRateVia.NestedHeldElsewhere))
                {
                    return await PinnedFill.SendAsync(dispatcher, operation.Point, operation.Connection, operation.Via, operation.Tenant!, ct);
                }
            case SharedRateVia.NestedHeldThroughPlatformElsewhere:
                using (ConnectionRoute.To(elsewhere: true))
                {
                    return await dispatcher.SendAsync(new ReadMeterAsPlatform(operation.Point, operation.Connection, operation.Via, operation.Tenant), context.Principal, ct);
                }
            default:
                return await dispatcher.SendAsync(new ReadMeterAsPlatform(operation.Point, operation.Connection, operation.Via), context.Principal, ct);
        }
    }
}

internal sealed class ReadMeterAsPlatformHandler(IConnections db, MeteredApi meter, TenantLedgerApi ledger, Dispatcher dispatcher) : IOperationHandler<ReadMeterAsPlatform, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterAsPlatform operation, OperationContext context, CancellationToken ct)
    {
        await LockWaits.AtAsync(db, operation.Point, sent: true, ct);
        if (operation.Via == SharedRateVia.NestedHeldThroughPlatformElsewhere)
        {
            return await PinnedFill.SendAsync(dispatcher, operation.Point, operation.Connection, operation.Via, operation.Tenant!, ct);
        }
        if (operation.Via == SharedRateVia.NestedExchangedTenant)
        {
            var tenants = (await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct)).Key;
            return (await meter.ReadExchangedAsync(operation.Point, (_, _) =>
            {
                ReadSharedRateHandler.Exchange();
                return Task.FromResult(Result<ProviderCredential>.Success(MeteredCredential.Of(tenants)));
            }, ct)).Map(r => r.Value);
        }
        if (operation.Via is SharedRateVia.NestedTenantClient or SharedRateVia.NestedPlatformClient)
        {
            var client = operation.Via == SharedRateVia.NestedTenantClient
                ? (await db.Ledgers.SingleAsync(c => c.Id == operation.Connection, ct)).Client
                : (await db.PlatformLedgers.SingleAsync(c => c.Id == operation.Connection, ct)).Client;
            return (await ledger.StatementAsync(ProviderCredential.ClientCredentials(client), ct)).Map(b => b.Balance);
        }
        var key = operation.Via switch
        {
            SharedRateVia.NestedTenant => (await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            SharedRateVia.NestedPlatformOnly => (await db.LockedMeters.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            SharedRateVia.NestedPartitionReadOnly => (await db.KeptMeters.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            _ => (await db.PlatformMeters.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
        };
        return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(key), ct)).Map(r => r.Value);
    }
}

/// <summary>
/// Where the meter's context connects, chosen per call: its configured database, or the other one a test gives, for what's sent
/// while it's set, however many sends down.
/// </summary>
internal static class ConnectionRoute
{
    private static readonly AsyncLocal<bool> Routed = new();

    public static bool Elsewhere => Routed.Value;

    public static IDisposable To(bool elsewhere)
    {
        var was = Routed.Value;
        Routed.Value = elsewhere;
        return new Restore(was);
    }

    private sealed class Restore(bool was) : IDisposable
    {
        public void Dispose() => Routed.Value = was;
    }
}

/// <summary>How long a fill, and a read it sends, wait on a lock, by its point; and the fill's hold before it sends, where a test holds one.</summary>
internal static class LockWaits
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (TaskCompletionSource Reached, TaskCompletionSource Go)> Held = new();

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Point, bool Sent), string> Seen = new();

    public static async Task AtAsync(IConnections db, string point, bool sent, CancellationToken ct)
    {
        Seen[(point, sent)] = await db.LockTimeoutAsync(ct);
        if (!sent && Held.TryGetValue(point, out var held))
        {
            held.Reached.TrySetResult();
            await held.Go.Task.WaitAsync(ct);
        }
    }
}

/// <summary>Sends a platform read as it admits a fill that asks for one.</summary>
internal sealed class SendsAsItAdmits(IServiceProvider services) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is ReadSharedRate { Via: SharedRateVia.Admitted } read)
        {
            var sent = await services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeterAsPlatform(read.Point, read.Connection, read.Via), context.Principal, ct);
            return sent.IsSuccess ? null : sent.Error;
        }
        return null;
    }
}

/// <summary>A read of one partition held to its caller (a member, or a caller held to the partition's parent), sent under a fill.</summary>
internal static class PinnedFill
{
    public const string Organization = "org-fill";

    public const string Subject = "ada";

    /// <summary>Each read's hold after its unit began and before it loads, where a test holds one; and that it got there.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (TaskCompletionSource Reached, TaskCompletionSource Go)> Held = new();

    /// <summary>The isolation each read ran at, by its point.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Isolation = new();

    public static Task<Result<decimal>> SendAsync(Dispatcher dispatcher, string point, Guid connection, SharedRateVia via, string tenant, CancellationToken ct) =>
        via is SharedRateVia.NestedMember or SharedRateVia.NestedMemberElsewhere
            ? dispatcher.SendAsync(new ReadMeterAsMember(tenant, point, connection), new Person(Subject), ct)
            : dispatcher.SendAsync(new ReadMeterAsHeld(tenant, point, connection), new Connection(Subject, Organization), ct);

    public static async Task<Result<decimal>> ReadAsync(IConnections db, MeteredApi meter, string point, Guid connection, CancellationToken ct)
    {
        Isolation[point] = await db.IsolationAsync(ct);
        if (Held.TryGetValue(point, out var held))
        {
            held.Reached.TrySetResult();
            await held.Go.Task.WaitAsync(ct);
        }
        var key = (await db.PlatformMeters.SingleAsync(c => c.Id == connection, ct)).Key;
        return (await meter.ReadAsync(point, MeteredCredential.Of(key), ct)).Map(r => r.Value);
    }
}

[Operation("probe.meter_read_as_member", "member")]
public sealed record ReadMeterAsMember(string Tenant, string Point, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadMeterAsMemberHandler(IConnections db, MeteredApi meter) : IOperationHandler<ReadMeterAsMember, decimal>
{
    public Task<Result<decimal>> HandleAsync(ReadMeterAsMember operation, OperationContext context, CancellationToken ct) =>
        PinnedFill.ReadAsync(db, meter, operation.Point, operation.Connection, ct);
}

[Operation("probe.meter_read_as_held", "member")]
public sealed record ReadMeterAsHeld(string Tenant, string Point, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadMeterAsHeldHandler(IConnections db, MeteredApi meter) : IOperationHandler<ReadMeterAsHeld, decimal>
{
    public Task<Result<decimal>> HandleAsync(ReadMeterAsHeld operation, OperationContext context, CancellationToken ct) =>
        PinnedFill.ReadAsync(db, meter, operation.Point, operation.Connection, ct);
}

/// <summary>The platform, members by the role their membership holds, a caller held to a parent; anyone else as a tenant's.</summary>
internal sealed class PinnedFillAccess : IAccessPolicy
{
    private static readonly TenantAccess Tenants = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        request.Principal is Person or Connection ? ValueTask.FromResult<Error?>(null) : Tenants.AuthorizeAsync(request, ct);
}
