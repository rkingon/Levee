using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A tenant's meter account, as the meter issued it.</summary>
[Credential]
public sealed partial record MeterKey(string Account, [property: Secret] string Key, string? Region = null);

/// <summary>A meter account a tenant brought, its key sealed on the row.</summary>
public sealed class MeterConnection : IAggregateRoot
{
    private MeterConnection(Guid id, string tenant, Sealed<MeterKey> key)
    {
        Id = id;
        Tenant = tenant;
        Key = key;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<MeterKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static MeterConnection Connect(Guid id, string tenant, MeterKey key) => new(id, tenant, Sealed.Of(key));

    public void Rotate(MeterKey key) => Key = Sealed.Of(key);
}

internal sealed class MeterConnectionsDb(DbContextOptions<MeterConnectionsDb> options) : DbContext(options)
{
    public const string Table = "meter_connections";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, key bytea not null);
        {LeveeSchema.Isolation(Table, "tenant")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<MeterConnection>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Key).HasColumnName("key");
        });
    }
}

/// <summary>The meter, read with a tenant's own account: its credential opened only as it's sent.</summary>
[Provider("metered")]
internal sealed class MeteredApi(ProviderClient<MeteredApi> meter)
{
    [ProviderAction("reading", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadAsync(string point, ProviderCredential credential, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(credential), ct);
}

internal static class MeteredCredential
{
    public static ProviderCredential Of(Sealed<MeterKey> key) => ProviderCredential.Headers(key, ("X-Meter-Account", k => k.Account), ("X-Meter-Key", k => k.Key));
}

[Operation("probe.meter_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectMeter(Guid Id, string Tenant, string Account, [property: Secret] string Key, string? Region = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>How the read has the connection's credential: loaded, loaded untracked, or its column alone.</summary>
public enum MeterLoad
{
    Tracked,
    Untracked,
    Column,
}

[Operation("probe.meter_read_with", "member")]
public sealed record ReadMeterWith(string Tenant, string Point, Guid Connection, MeterLoad Load = MeterLoad.Tracked, string Member = "") : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_connect_and_read", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectMeterAndRead(Guid Id, string Tenant, string Point, [property: Secret] string Key) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_keep", "member")]
public sealed record KeepMeterKey(string Tenant, Guid Connection) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_read_kept", "member")]
public sealed record ReadMeterKept(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_move_key", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MoveMeterKey(string Tenant, Guid From, Guid To) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectMeterHandler(MeterConnectionsDb db) : IOperationHandler<ConnectMeter, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectMeter operation, OperationContext context, CancellationToken ct)
    {
        var key = new MeterKey(operation.Account, operation.Key, operation.Region);
        if (await db.Set<MeterConnection>().SingleOrDefaultAsync(c => c.Id == operation.Id, ct) is { } connected)
        {
            connected.Rotate(key);
        }
        else
        {
            db.Add(MeterConnection.Connect(operation.Id, operation.Tenant, key));
        }
        return Unit.Value;
    }
}

internal sealed class ReadMeterWithHandler(MeterConnectionsDb db, MeteredApi meter) : IOperationHandler<ReadMeterWith, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterWith operation, OperationContext context, CancellationToken ct)
    {
        var key = operation.Load switch
        {
            MeterLoad.Tracked => (await db.Set<MeterConnection>().SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            MeterLoad.Untracked => (await db.Set<MeterConnection>().AsNoTracking().SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            _ => await db.Set<MeterConnection>().Where(c => c.Id == operation.Connection).Select(c => c.Key).SingleAsync(ct),
        };
        var credential = operation.Member == "Region" ? ProviderCredential.Header(key, "X-Meter-Region", k => k.Region) : MeteredCredential.Of(key);
        return (await meter.ReadAsync(operation.Point, credential, ct)).Map(r => r.Value);
    }
}

internal sealed class ConnectMeterAndReadHandler(MeterConnectionsDb db, IFlush flush, MeteredApi meter) : IOperationHandler<ConnectMeterAndRead, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ConnectMeterAndRead operation, OperationContext context, CancellationToken ct)
    {
        db.Add(MeterConnection.Connect(operation.Id, operation.Tenant, new MeterKey("acct", operation.Key)));
        await flush.FlushAsync(ct);
        var reloaded = await db.Set<MeterConnection>().AsNoTracking().SingleAsync(c => c.Id == operation.Id, ct);
        return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(reloaded.Key), ct)).Map(r => r.Value);
    }
}

internal sealed class KeepMeterKeyHandler(MeterConnectionsDb db) : IOperationHandler<KeepMeterKey, Unit>
{
    public static Sealed<MeterKey>? Kept { get; set; }

    public async Task<Result<Unit>> HandleAsync(KeepMeterKey operation, OperationContext context, CancellationToken ct)
    {
        Kept = (await db.Set<MeterConnection>().SingleAsync(c => c.Id == operation.Connection, ct)).Key;
        return Unit.Value;
    }
}

internal sealed class ReadMeterKeptHandler(MeteredApi meter) : IOperationHandler<ReadMeterKept, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterKept operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, MeteredCredential.Of(KeepMeterKeyHandler.Kept!), ct)).Map(r => r.Value);
}

internal sealed class MoveMeterKeyHandler(MeterConnectionsDb db) : IOperationHandler<MoveMeterKey, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MoveMeterKey operation, OperationContext context, CancellationToken ct)
    {
        var from = await db.Set<MeterConnection>().SingleAsync(c => c.Id == operation.From, ct);
        var to = await db.Set<MeterConnection>().SingleAsync(c => c.Id == operation.To, ct);
        db.Entry(to).Property(c => c.Key).CurrentValue = from.Key;
        return Unit.Value;
    }
}
