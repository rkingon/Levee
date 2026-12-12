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

/// <summary>A tenant's own OAuth client at the ledger, as the ledger issued it.</summary>
[Credential]
public sealed partial record LedgerClient(string ClientId, [property: Secret] string Secret);

/// <summary>A ledger account a tenant brought: its own client, sealed on the row.</summary>
public sealed class LedgerConnection : IAggregateRoot
{
    private LedgerConnection(Guid id, string tenant, Sealed<LedgerClient> client)
    {
        Id = id;
        Tenant = tenant;
        Client = client;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<LedgerClient> Client { get; private set; }

    public uint Version { get; private set; }

    public static LedgerConnection Connect(Guid id, string tenant, LedgerClient client) => new(id, tenant, Sealed.Of(client));

    public void Rotate(LedgerClient client) => Client = Sealed.Of(client);
}

/// <summary>A meter account the platform holds, its key sealed on a row of a table only the platform writes.</summary>
public sealed class PlatformMeterConnection : IAggregateRoot
{
    private PlatformMeterConnection(Guid id, Sealed<MeterKey> key)
    {
        Id = id;
        Key = key;
    }

    public Guid Id { get; private set; }

    public Sealed<MeterKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static PlatformMeterConnection Connect(Guid id, MeterKey key) => new(id, Sealed.Of(key));
}

/// <summary>A ledger client the platform holds, sealed on a row of a table only the platform writes.</summary>
public sealed class PlatformLedgerConnection : IAggregateRoot
{
    private PlatformLedgerConnection(Guid id, Sealed<LedgerClient> client)
    {
        Id = id;
        Client = client;
    }

    public Guid Id { get; private set; }

    public Sealed<LedgerClient> Client { get; private set; }

    public uint Version { get; private set; }

    public static PlatformLedgerConnection Connect(Guid id, LedgerClient client) => new(id, Sealed.Of(client));
}

/// <summary>A meter account on a table only the platform reaches at all (EnablePlatformOnly): not yet sent under a fill kept for everyone.</summary>
public sealed class LockedMeterConnection : IAggregateRoot
{
    private LockedMeterConnection(Guid id, Sealed<MeterKey> key)
    {
        Id = id;
        Key = key;
    }

    public Guid Id { get; private set; }

    public Sealed<MeterKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static LockedMeterConnection Connect(Guid id, MeterKey key) => new(id, Sealed.Of(key));
}

/// <summary>A meter account the platform keeps for a tenant (EnableScopePartitionReadOnly): the tenant's to read, the platform's to write, and no fill's.</summary>
public sealed class KeptMeterConnection : IAggregateRoot
{
    private KeptMeterConnection(Guid id, string tenant, Sealed<MeterKey> key)
    {
        Id = id;
        Tenant = tenant;
        Key = key;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<MeterKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static KeptMeterConnection Connect(Guid id, string tenant, MeterKey key) => new(id, tenant, Sealed.Of(key));
}

internal sealed class MeterConnectionsDb(DbContextOptions<MeterConnectionsDb> options) : DbContext(options)
{
    public const string Table = "meter_connections";

    public const string LedgerTable = "ledger_connections";

    public const string PlatformTable = "platform_meter_connections";

    public const string LockedTable = "locked_meter_connections";

    public const string KeptTable = "kept_meter_connections";

    public const string PlatformLedgerTable = "platform_ledger_connections";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, key bytea not null);
        {LeveeSchema.Isolation(Table, "tenant")}
        create table {LedgerTable} (id uuid primary key, tenant text not null, client bytea not null);
        {LeveeSchema.Isolation(LedgerTable, "tenant")}
        create table {PlatformTable} (id uuid primary key, key bytea not null);
        {LeveeSchema.Shared(PlatformTable)}
        create table {LockedTable} (id uuid primary key, key bytea not null);
        {LeveeSchema.PlatformOnly(LockedTable)}
        create table {KeptTable} (id uuid primary key, tenant text not null, key bytea not null);
        {LeveeSchema.PartitionReadOnly(KeptTable, "tenant")}
        create table {PlatformLedgerTable} (id uuid primary key, client bytea not null);
        {LeveeSchema.Shared(PlatformLedgerTable)}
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
        modelBuilder.Entity<LedgerConnection>(e =>
        {
            e.ToTable(LedgerTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Client).HasColumnName("client");
        });
        modelBuilder.Entity<PlatformMeterConnection>(e =>
        {
            e.ToTable(PlatformTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Key).HasColumnName("key");
        });
        modelBuilder.Entity<PlatformLedgerConnection>(e =>
        {
            e.ToTable(PlatformLedgerTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Client).HasColumnName("client");
        });
        modelBuilder.Entity<LockedMeterConnection>(e =>
        {
            e.ToTable(LockedTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Key).HasColumnName("key");
        });
        modelBuilder.Entity<KeptMeterConnection>(e =>
        {
            e.ToTable(KeptTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Key).HasColumnName("key");
        });
    }
}

/// <summary>The ledger, as each tenant's own client: its token had per connection by Levee.</summary>
[Provider("tenant_ledger")]
internal sealed class TenantLedgerApi(ProviderClient<TenantLedgerApi> ledger)
{
    [ProviderAction("statement", Acts.Reads, Billed = true)]
    public Task<Result<LedgerBalance>> StatementAsync(ProviderCredential client, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("statement").WithCredential(client), ct);
}

internal sealed record TenantLedgerSettings(Uri TokenUrl);

[Operation("probe.ledger_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectLedger(Guid Id, string Tenant, string ClientId, [property: Secret] string Secret) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.ledger_statement", "member")]
public sealed record ReadLedgerStatement(string Tenant, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectLedgerHandler(IConnections db) : IOperationHandler<ConnectLedger, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectLedger operation, OperationContext context, CancellationToken ct)
    {
        var client = new LedgerClient(operation.ClientId, operation.Secret);
        if (await db.Ledgers.SingleOrDefaultAsync(c => c.Id == operation.Id, ct) is { } connected)
        {
            connected.Rotate(client);
        }
        else
        {
            db.Add(LedgerConnection.Connect(operation.Id, operation.Tenant, client));
        }
        return Unit.Value;
    }
}

internal sealed class ReadLedgerStatementHandler(IConnections db, TenantLedgerApi ledger) : IOperationHandler<ReadLedgerStatement, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadLedgerStatement operation, OperationContext context, CancellationToken ct)
    {
        var connection = await db.Ledgers.SingleAsync(c => c.Id == operation.Connection, ct);
        return (await ledger.StatementAsync(ProviderCredential.ClientCredentials(connection.Client), ct)).Map(b => b.Balance);
    }
}

/// <summary>
/// The connections, as the handlers reach them: an interface, so the test assembly's generated registration adds no second
/// context to every other test's host, as it would a concrete one a handler takes.
/// </summary>
internal interface IConnections
{
    IQueryable<MeterConnection> Meters { get; }

    IQueryable<LedgerConnection> Ledgers { get; }

    IQueryable<PlatformMeterConnection> PlatformMeters { get; }

    IQueryable<LockedMeterConnection> LockedMeters { get; }

    IQueryable<KeptMeterConnection> KeptMeters { get; }

    IQueryable<PlatformLedgerConnection> PlatformLedgers { get; }

    void Add(object connection);

    void SetKey(MeterConnection connection, Sealed<MeterKey> key);

    Task<string> IsolationAsync(CancellationToken ct);

    Task<string> LockTimeoutAsync(CancellationToken ct);
}

internal sealed class EfConnections(MeterConnectionsDb db) : IConnections
{
    public IQueryable<MeterConnection> Meters => db.Set<MeterConnection>();

    public IQueryable<LedgerConnection> Ledgers => db.Set<LedgerConnection>();

    public IQueryable<PlatformMeterConnection> PlatformMeters => db.Set<PlatformMeterConnection>();

    public IQueryable<LockedMeterConnection> LockedMeters => db.Set<LockedMeterConnection>();

    public IQueryable<KeptMeterConnection> KeptMeters => db.Set<KeptMeterConnection>();

    public IQueryable<PlatformLedgerConnection> PlatformLedgers => db.Set<PlatformLedgerConnection>();

    public void Add(object connection) => db.Add(connection);

    public void SetKey(MeterConnection connection, Sealed<MeterKey> key) => db.Entry(connection).Property(c => c.Key).CurrentValue = key;

    public async Task<string> IsolationAsync(CancellationToken ct) =>
        (await db.Database.SqlQueryRaw<string>("select current_setting('transaction_isolation') as \"Value\"").ToListAsync(ct)).Single();

    public async Task<string> LockTimeoutAsync(CancellationToken ct) =>
        (await db.Database.SqlQueryRaw<string>("select setting || ' ' || source as \"Value\" from pg_settings where name = 'lock_timeout'").ToListAsync(ct)).Single();
}

/// <summary>The meter, read with a tenant's own account: its credential opened only as it's sent.</summary>
[Provider("metered")]
internal sealed class MeteredApi(ProviderClient<MeteredApi> meter)
{
    [ProviderAction("reading", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadAsync(string point, ProviderCredential credential, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(credential), ct);

    [ProviderAction("reading.exchanged", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadExchangedAsync(string point, ProviderCredentialExchange exchange, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(exchange), ct);

    [ProviderAction("reading.keyed", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadKeyedAsync(string point, ProviderCredential credential, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"{ProviderCredential.InPath}/readings/{Uri.EscapeDataString(point)}").WithCredential(credential), ct);

    /// <summary>An exchanged credential the meter refuses with a 401, which the read answers as refused.</summary>
    [ProviderAction("reading.exchanged_refusable", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadExchangedRefusableAsync(string point, ProviderCredentialExchange exchange, CancellationToken ct) =>
        meter.SendAsync(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(exchange),
            reply => reply.Status == System.Net.HttpStatusCode.Unauthorized ? reply.CredentialRefused() : reply.Read<MeterReading>(), ct);
}

internal static class MeteredCredential
{
    public static ProviderCredential Of(Sealed<MeterKey> key) => ProviderCredential.Headers(key, ("X-Meter-Account", k => k.Account), ("X-Meter-Key", k => k.Key));

    /// <summary>The credential in the form named: several headers by default.</summary>
    public static ProviderCredential As(Sealed<MeterKey> key, string form) => form switch
    {
        "Region" => ProviderCredential.Header(key, "X-Meter-Region", k => k.Region),
        "Bearer" => ProviderCredential.Bearer(key, k => k.Key),
        "Header" => ProviderCredential.Header(key, "X-Meter-Key", k => k.Key),
        "Basic" => ProviderCredential.Basic(key, k => k.Account, k => k.Key),
        "Path" => ProviderCredential.Path(key, k => k.Key),
        _ => Of(key),
    };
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

/// <summary>The meter read through an exchange of the app's that hands back the connection's sealed credential.</summary>
[Operation("probe.meter_read_exchanged_sealed", "member")]
public sealed record ReadMeterExchangedSealed(string Tenant, string Point, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadMeterExchangedSealedHandler(IConnections db, MeteredApi meter) : IOperationHandler<ReadMeterExchangedSealed, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterExchangedSealed operation, OperationContext context, CancellationToken ct)
    {
        var key = (await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct)).Key;
        return (await meter.ReadExchangedAsync(operation.Point, (_, _) => Task.FromResult(Result<ProviderCredential>.Success(MeteredCredential.Of(key))), ct))
            .Map(r => r.Value);
    }
}

/// <summary>
/// The meter read through an exchange handing back <paramref name="First"/>'s sealed credential, then, once the meter refuses
/// it, <paramref name="Second"/>'s; the credential refused handed back to it is kept, for a later operation to send.
/// </summary>
[Operation("probe.meter_read_exchanged_twice", "member")]
public sealed record ReadMeterExchangedTwice(string Tenant, string Point, Guid First, Guid Second) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadMeterExchangedTwiceHandler(IConnections db, MeteredApi meter) : IOperationHandler<ReadMeterExchangedTwice, decimal>
{
    public static ProviderCredential? Refused { get; set; }

    public async Task<Result<decimal>> HandleAsync(ReadMeterExchangedTwice operation, OperationContext context, CancellationToken ct)
    {
        var first = (await db.Meters.SingleAsync(c => c.Id == operation.First, ct)).Key;
        var second = (await db.Meters.SingleAsync(c => c.Id == operation.Second, ct)).Key;
        return (await meter.ReadExchangedRefusableAsync(operation.Point, (refused, _) =>
        {
            Refused ??= refused;
            return Task.FromResult(Result<ProviderCredential>.Success(MeteredCredential.Of(refused is null ? first : second)));
        }, ct)).Map(r => r.Value);
    }
}

/// <summary>Sends the credential an exchange was handed back as refused, from an operation of its own.</summary>
[Operation("probe.meter_read_refused", "member")]
public sealed record ReadMeterRefused(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadMeterRefusedHandler(MeteredApi meter) : IOperationHandler<ReadMeterRefused, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterRefused operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ReadMeterExchangedTwiceHandler.Refused!, ct)).Map(r => r.Value);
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

internal sealed class ConnectMeterHandler(IConnections db) : IOperationHandler<ConnectMeter, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectMeter operation, OperationContext context, CancellationToken ct)
    {
        var key = new MeterKey(operation.Account, operation.Key, operation.Region);
        if (await db.Meters.SingleOrDefaultAsync(c => c.Id == operation.Id, ct) is { } connected)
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

internal sealed class ReadMeterWithHandler(IConnections db, MeteredApi meter) : IOperationHandler<ReadMeterWith, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterWith operation, OperationContext context, CancellationToken ct)
    {
        var key = operation.Load switch
        {
            MeterLoad.Tracked => (await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            MeterLoad.Untracked => (await db.Meters.AsNoTracking().SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            _ => await db.Meters.Where(c => c.Id == operation.Connection).Select(c => c.Key).SingleAsync(ct),
        };
        var credential = MeteredCredential.As(key, operation.Member);
        return (operation.Member == "Path" ? await meter.ReadKeyedAsync(operation.Point, credential, ct) : await meter.ReadAsync(operation.Point, credential, ct))
            .Map(r => r.Value);
    }
}

internal sealed class ConnectMeterAndReadHandler(IConnections db, IFlush flush, MeteredApi meter) : IOperationHandler<ConnectMeterAndRead, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ConnectMeterAndRead operation, OperationContext context, CancellationToken ct)
    {
        db.Add(MeterConnection.Connect(operation.Id, operation.Tenant, new MeterKey("acct", operation.Key)));
        await flush.FlushAsync(ct);
        var reloaded = await db.Meters.AsNoTracking().SingleAsync(c => c.Id == operation.Id, ct);
        return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(reloaded.Key), ct)).Map(r => r.Value);
    }
}

internal sealed class KeepMeterKeyHandler(IConnections db) : IOperationHandler<KeepMeterKey, Unit>
{
    public static Sealed<MeterKey>? Kept { get; set; }

    public async Task<Result<Unit>> HandleAsync(KeepMeterKey operation, OperationContext context, CancellationToken ct)
    {
        Kept = (await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct)).Key;
        return Unit.Value;
    }
}

internal sealed class ReadMeterKeptHandler(MeteredApi meter) : IOperationHandler<ReadMeterKept, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterKept operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, MeteredCredential.Of(KeepMeterKeyHandler.Kept!), ct)).Map(r => r.Value);
}

internal sealed class MoveMeterKeyHandler(IConnections db) : IOperationHandler<MoveMeterKey, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MoveMeterKey operation, OperationContext context, CancellationToken ct)
    {
        var from = await db.Meters.SingleAsync(c => c.Id == operation.From, ct);
        var to = await db.Meters.SingleAsync(c => c.Id == operation.To, ct);
        db.SetKey(to, from.Key);
        return Unit.Value;
    }
}
