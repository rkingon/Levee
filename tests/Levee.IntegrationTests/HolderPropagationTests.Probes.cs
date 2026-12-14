using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A project's agent's meter account, its key sealed on a row held by the agent.</summary>
public sealed class HeldMeter : IAggregateRoot
{
    private HeldMeter(Guid id, string tenant, string? holder, string name, Sealed<MeterKey> key)
    {
        Id = id;
        Tenant = tenant;
        Holder = holder;
        Name = name;
        Key = key;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string? Holder { get; private set; }

    public string Name { get; private set; }

    public Sealed<MeterKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static HeldMeter Connect(Guid id, string tenant, string? holder, string name, MeterKey key) => new(id, tenant, holder, name, Sealed.Of(key));

    public void Rotate(MeterKey key) => Key = Sealed.Of(key);

    public void HeldBy(string? holder) => Holder = holder;
}

/// <summary>What a held job, or a keyed write, left: whose it was, and what it saw.</summary>
public sealed class HeldMark : IAggregateRoot
{
    private HeldMark(Guid id, string tenant, string? holder, string seen)
    {
        Id = id;
        Tenant = tenant;
        Holder = holder;
        Seen = seen;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string? Holder { get; private set; }

    public string Seen { get; private set; }

    public uint Version { get; private set; }

    public static HeldMark Of(string tenant, string? holder, string seen) => new(Guid.CreateVersion7(), tenant, holder, seen);
}

internal sealed class HeldMetersDb(DbContextOptions<HeldMetersDb> options) : DbContext(options)
{
    public const string Meters = "held_meters";

    public const string Marks = "held_marks";

    public static string Sql { get; } = $"""
        create table {Meters} (id uuid primary key, tenant text not null, holder text, name text not null, key bytea not null);
        {LeveeSchema.Isolation(Meters, "tenant")}
        {LeveeSchema.HolderIsolation(Meters, "holder")}
        create table {Marks} (id uuid primary key, tenant text not null, holder text, seen text not null);
        {LeveeSchema.Isolation(Marks, "tenant")}
        {LeveeSchema.HolderIsolation(Marks, "holder")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<HeldMeter>(e =>
        {
            e.ToTable(Meters);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Holder).HasColumnName("holder");
            e.Property(c => c.Name).HasColumnName("name");
            e.Property(c => c.Key).HasColumnName("key");
            e.HasScopeIsolation(c => c.Tenant);
            e.HasScopeHolderIsolation(c => c.Holder);
        });
        modelBuilder.Entity<HeldMark>(e =>
        {
            e.ToTable(Marks);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Holder).HasColumnName("holder");
            e.Property(c => c.Seen).HasColumnName("seen");
            e.HasScopeIsolation(c => c.Tenant);
            e.HasScopeHolderIsolation(c => c.Holder);
        });
    }
}

/// <summary>The held tables, as the handlers reach them: an interface, so no other test's host gets a second context.</summary>
internal interface IHeldMeters
{
    IQueryable<HeldMeter> Meters { get; }

    IQueryable<HeldMark> Marks { get; }

    void Add(object row);
}

internal sealed class EfHeldMeters(HeldMetersDb db) : IHeldMeters
{
    public IQueryable<HeldMeter> Meters => db.Set<HeldMeter>();

    public IQueryable<HeldMark> Marks => db.Set<HeldMark>();

    public void Add(object row) => db.Add(row);
}

[Operation("probe.held_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HeldConnect(Guid Id, string Tenant, string Name, string Account, [property: Secret] string Key) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldConnectHandler(IHeldMeters db) : IOperationHandler<HeldConnect, Unit>
{
    public Task<Result<Unit>> HandleAsync(HeldConnect operation, OperationContext context, CancellationToken ct)
    {
        db.Add(HeldMeter.Connect(operation.Id, operation.Tenant, context.Scope.Holder, operation.Name, new MeterKey(operation.Account, operation.Key)));
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

/// <summary>Each meter the caller sees, by name: kept for every caller alike, so only its holder tells one answer from another.</summary>
[Operation("probe.held_list", "member"), Cached(Seconds = 300, Shared = true)]
public sealed record HeldList(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldListHandler(IHeldMeters db) : IOperationHandler<HeldList, string>
{
    public static int Runs;

    public async Task<Result<string>> HandleAsync(HeldList operation, OperationContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref Runs);
        return string.Join(",", await db.Meters.OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(ct));
    }
}

/// <summary>A keyed write answering whose it was and a value of its own run: what a replay of it gives back.</summary>
[Operation("probe.held_echo", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HeldEcho(string Tenant, string Text) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldEchoHandler(IHeldMeters db) : IOperationHandler<HeldEcho, string>
{
    public Task<Result<string>> HandleAsync(HeldEcho operation, OperationContext context, CancellationToken ct)
    {
        var mark = HeldMark.Of(operation.Tenant, context.Scope.Holder, operation.Text);
        db.Add(mark);
        return Task.FromResult(Result<string>.Success($"{operation.Text}@{context.Scope.Holder ?? "none"}#{mark.Id:N}"));
    }
}

/// <summary>A meter read with the connection's own key: a credential opened by its holder's call.</summary>
[Operation("probe.held_read", "member", Errors = ["probe.unseen"])]
public sealed record HeldRead(string Tenant, string Point, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldReadHandler(IHeldMeters db, MeteredApi meter) : IOperationHandler<HeldRead, decimal>
{
    public async Task<Result<decimal>> HandleAsync(HeldRead operation, OperationContext context, CancellationToken ct)
    {
        var connection = await db.Meters.SingleOrDefaultAsync(c => c.Id == operation.Connection, ct);
        if (connection is null)
        {
            return Error.NotFound("probe.unseen", "No such connection here.");
        }
        return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(connection.Key), ct)).Map(r => r.Value);
    }
}

/// <summary>Enqueues a job that marks what its run sees: held as its enqueuer was.</summary>
[Operation("probe.held_enqueue", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HeldEnqueue(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldEnqueueHandler(IJobs jobs) : IOperationHandler<HeldEnqueue, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HeldEnqueue operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new HeldMarkSeen(operation.Tenant), null, ct);
        return Unit.Value;
    }
}

[Operation("probe.held_mark_seen", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HeldMarkSeen(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldMarkSeenHandler(IHeldMeters db) : IOperationHandler<HeldMarkSeen, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HeldMarkSeen operation, OperationContext context, CancellationToken ct)
    {
        var seen = string.Join(",", await db.Meters.OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(ct));
        db.Add(HeldMark.Of(operation.Tenant, context.Scope.Holder, $"job:{seen}"));
        return Unit.Value;
    }
}

/// <summary>What manages every agent's connections: lists them all, rotates one's key, or gives one to an agent.</summary>
[Operation("probe.held_manage", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
public sealed record HeldManage(string Tenant, Guid Connection, string? RotateTo = null, string? GiveTo = null) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldManageHandler(IHeldMeters db) : IOperationHandler<HeldManage, string>
{
    public async Task<Result<string>> HandleAsync(HeldManage operation, OperationContext context, CancellationToken ct)
    {
        var connection = await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct);
        if (operation.RotateTo is { } key)
        {
            connection.Rotate(new MeterKey("rotated", key));
        }
        if (operation.GiveTo is { } holder)
        {
            connection.HeldBy(holder);
        }
        return string.Join(",", await db.Meters.OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(ct));
    }
}

/// <summary>An every-holder read that tries to send with an agent's key: refused, never opened.</summary>
[Operation("probe.held_manage_send", "member", Holders = Holders.Any)]
public sealed record HeldManageSend(string Tenant, string Point, Guid Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldManageSendHandler(IHeldMeters db, MeteredApi meter) : IOperationHandler<HeldManageSend, decimal>
{
    public async Task<Result<decimal>> HandleAsync(HeldManageSend operation, OperationContext context, CancellationToken ct)
    {
        var connection = await db.Meters.SingleAsync(c => c.Id == operation.Connection, ct);
        return (await meter.ReadAsync(operation.Point, MeteredCredential.Of(connection.Key), ct)).Map(r => r.Value);
    }
}
