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
}

/// <summary>A meter rate every tenant asks alike, kept for all of them: what's sent for it is every tenant's answer.</summary>
[Operation("probe.meter_rate_shared", "system", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record ReadSharedRate(string Point, Guid Connection, SharedRateVia Via) : IOperation<decimal>;

[Operation("probe.meter_read_as_platform", "system", Platform = true)]
public sealed record ReadMeterAsPlatform(string Point, Guid Connection, SharedRateVia Via) : IOperation<decimal>;

internal sealed class ReadSharedRateHandler(IConnections db, MeteredApi meter, TenantLedgerApi ledger, Dispatcher dispatcher) : IOperationHandler<ReadSharedRate, decimal>
{
    private static int _exchanged;

    public static int Exchanged => _exchanged;

    public static void Exchange() => Interlocked.Increment(ref _exchanged);

    /// <summary>The isolation the last fill read at.</summary>
    public static string? Isolation { get; private set; }

    public async Task<Result<decimal>> HandleAsync(ReadSharedRate operation, OperationContext context, CancellationToken ct)
    {
        switch (operation.Via)
        {
            case SharedRateVia.Platform:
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
            default:
                return await dispatcher.SendAsync(new ReadMeterAsPlatform(operation.Point, operation.Connection, operation.Via), context.Principal, ct);
        }
    }
}

internal sealed class ReadMeterAsPlatformHandler(IConnections db, MeteredApi meter, TenantLedgerApi ledger) : IOperationHandler<ReadMeterAsPlatform, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterAsPlatform operation, OperationContext context, CancellationToken ct)
    {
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
