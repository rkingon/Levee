using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>An <see cref="Idempotency.Conflicts"/> create that a repeat would make again, refused as it commits.</summary>
public sealed class ConflictsCreateTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Logs _logs = new();

    public void Dispose() => _logs.Dispose();

    private async Task<IHost> BuildAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'gadgets'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table gadgets (id uuid primary key, tenant text not null, label text not null, unique (id, label));
                {LeveeSchema.Isolation("gadgets", "tenant")}
                create table pins (id uuid primary key, tenant text not null, code text not null, unique (tenant, code));
                {LeveeSchema.Isolation("pins", "tenant")}
                create table pin_marks (id uuid primary key, pin_id uuid not null references pins (id) on delete cascade, tenant text not null,
                  note text not null);
                {LeveeSchema.Isolation("pin_marks", "tenant")}
                {LeveeSchema.ChildOf("pin_marks", "pin_id", "pins", "id", "tenant")}
                create table widgets (id uuid primary key, tenant text not null, serial text unique);
                {LeveeSchema.Isolation("widgets", "tenant")}
                create table tickets (id uuid primary key, tenant text not null, number bigint generated always as identity unique);
                {LeveeSchema.Isolation("tickets", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<GadgetsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<GadgetsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_create_keyed_by_an_id_its_call_made_with_nothing_unique_is_refused_and_writes_nothing()
    {
        using var host = await BuildAsync();
        var (tenant, ada) = NewTenant();

        // Its one unique key holds the made id, so a repeat is a new key: nothing would refuse it.
        var made = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new MakeGadget(tenant, "spare"), ada, Ct);

        Assert.Equal(ErrorKind.Internal, made.Error?.Kind);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("probe.gadget_make declares Idempotency.Conflicts", StringComparison.Ordinal) == true
            && e.Exception.Message.Contains("creates Gadget keyed by context.NewId()", StringComparison.Ordinal));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from gadgets where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_typed_id_its_call_made_is_one_and_a_unique_column_left_null_refuses_no_repeat()
    {
        using var host = await BuildAsync();
        var (tenant, ada) = NewTenant();

        var made = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new MakeWidget(tenant, Serial: null, PinLater: null), ada, Ct);

        Assert.Equal(ErrorKind.Internal, made.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from widgets where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_unique_column_set_or_a_natural_key_added_by_a_later_flush_refuses_the_repeat()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        Assert.True((await dispatcher.SendAsync(new MakeWidget(tenant, Serial: $"s-{tenant}", PinLater: null), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new MakeWidget(tenant, Serial: null, PinLater: "silver"), ada, Ct)).IsSuccess);
        var again = await dispatcher.SendAsync(new MakeWidget(tenant, Serial: null, PinLater: "silver"), ada, Ct);

        Assert.Equal(LeveeErrors.Conflict, again.Error?.Code);
    }

    [Fact]
    public async Task A_row_keyed_by_the_callers_id_beside_one_keyed_by_a_made_id_is_refused_by_its_key_on_a_repeat()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var widget = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new PairWidgets(tenant, widget), ada, Ct)).IsSuccess);
        var again = await dispatcher.SendAsync(new PairWidgets(tenant, widget), ada, Ct);

        Assert.Equal(LeveeErrors.Conflict, again.Error?.Code);
    }

    [Fact]
    public async Task A_unique_value_the_store_generates_refuses_no_repeat()
    {
        using var host = await BuildAsync();
        var (tenant, ada) = NewTenant();

        // Its number is unique, but each repeat is given a new one: nothing would refuse it.
        var made = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new MakeTicket(tenant), ada, Ct);

        Assert.Equal(ErrorKind.Internal, made.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from tickets where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_create_keyed_by_the_callers_id_is_refused_by_its_key_on_a_repeat()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var gadget = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new PutGadget(tenant, gadget, "spare"), ada, Ct)).IsSuccess);
        var again = await dispatcher.SendAsync(new PutGadget(tenant, gadget, "spare"), ada, Ct);

        Assert.Equal(LeveeErrors.Conflict, again.Error?.Code);
    }

    [Fact]
    public async Task A_create_with_a_unique_natural_key_and_children_keyed_by_made_ids_is_refused_by_that_key_on_a_repeat()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        Assert.True((await dispatcher.SendAsync(new IssuePin(tenant, "gold"), ada, Ct)).IsSuccess);
        var again = await dispatcher.SendAsync(new IssuePin(tenant, "gold"), ada, Ct);

        Assert.Equal(LeveeErrors.Conflict, again.Error?.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pin_marks where tenant = $1", tenant));
    }
}

public sealed class Gadget(Guid id, string tenant, string label) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public string Label { get; private set; } = label;
}

public readonly record struct WidgetId(Guid Value);

public sealed class Widget(WidgetId id, string tenant, string? serial) : IAggregateRoot
{
    public WidgetId Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public string? Serial { get; private set; } = serial;
}

public sealed class Ticket(Guid id, string tenant) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public long Number { get; private set; }
}

public sealed class Pin : IAggregateRoot
{
    public Guid Id { get; set; }

    public string Tenant { get; set; } = "";

    public string Code { get; set; } = "";

    public List<PinMark> Marks { get; private set; } = [];
}

public sealed class PinMark
{
    public Guid Id { get; set; }

    public Guid PinId { get; set; }

    public string Tenant { get; set; } = "";

    public string Note { get; set; } = "";
}

internal sealed class GadgetsDb(DbContextOptions<GadgetsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Gadget>(e =>
        {
            e.ToTable("gadgets");
            e.Property(g => g.Id).HasColumnName("id");
            e.Property(g => g.Tenant).HasColumnName("tenant");
            e.Property(g => g.Label).HasColumnName("label");
            e.HasIndex(g => new { g.Id, g.Label }).IsUnique();
        });
        modelBuilder.Entity<Widget>(e =>
        {
            e.ToTable("widgets");
            e.Property(w => w.Id).HasColumnName("id").HasConversion(id => id.Value, value => new WidgetId(value));
            e.Property(w => w.Tenant).HasColumnName("tenant");
            e.Property(w => w.Serial).HasColumnName("serial");
            e.HasIndex(w => w.Serial).IsUnique();
        });
        modelBuilder.Entity<Ticket>(e =>
        {
            e.ToTable("tickets");
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Number).HasColumnName("number").UseIdentityAlwaysColumn();
            e.HasIndex(t => t.Number).IsUnique();
        });
        modelBuilder.Entity<Pin>(e =>
        {
            e.ToTable("pins");
            e.Property(b => b.Id).HasColumnName("id");
            e.Property(b => b.Tenant).HasColumnName("tenant");
            e.Property(b => b.Code).HasColumnName("code");
            e.HasIndex(b => new { b.Tenant, b.Code }).IsUnique();
            e.HasMany(b => b.Marks).WithOne().HasForeignKey(m => m.PinId).IsRequired();
        });
        modelBuilder.Entity<PinMark>(e =>
        {
            e.ToTable("pin_marks");
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.PinId).HasColumnName("pin_id");
            e.Property(m => m.Tenant).HasColumnName("tenant");
            e.Property(m => m.Note).HasColumnName("note");
        });
    }
}

public interface IGadgets : IRepository<Gadget>
{
    void Add(Gadget gadget);

    void Add(Pin pin);

    void Add(Widget widget);

    void Add(Ticket ticket);
}

[Adapter]
internal sealed class EfGadgets(GadgetsDb db) : IGadgets
{
    public void Add(Gadget gadget) => db.Add(gadget);

    public void Add(Pin pin) => db.Add(pin);

    public void Add(Widget widget) => db.Add(widget);

    public void Add(Ticket ticket) => db.Add(ticket);
}

[Operation("probe.gadget_make", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record MakeGadget(string Tenant, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.gadget_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record PutGadget(string Tenant, Guid Gadget, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.pin_issue", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssuePin(string Tenant, string Code) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class MakeGadgetHandler(IGadgets gadgets) : IOperationHandler<MakeGadget, Unit>
{
    public Task<Result<Unit>> HandleAsync(MakeGadget operation, OperationContext context, CancellationToken ct)
    {
        gadgets.Add(new Gadget(context.NewId(), operation.Tenant, operation.Label));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class PutGadgetHandler(IGadgets gadgets) : IOperationHandler<PutGadget, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutGadget operation, OperationContext context, CancellationToken ct)
    {
        gadgets.Add(new Gadget(operation.Gadget, operation.Tenant, operation.Label));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class IssuePinHandler(IGadgets gadgets) : IOperationHandler<IssuePin, Unit>
{
    public Task<Result<Unit>> HandleAsync(IssuePin operation, OperationContext context, CancellationToken ct)
    {
        var pin = new Pin { Id = context.NewId(), Tenant = operation.Tenant, Code = operation.Code };
        pin.Marks.Add(new PinMark { Id = context.NewId(), PinId = pin.Id, Tenant = operation.Tenant, Note = "issued" });
        gadgets.Add(pin);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>A widget keyed by a typed id its call makes; then, after a flush, a pin by its natural key.</summary>
[Operation("probe.widget_make", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record MakeWidget(string Tenant, string? Serial, string? PinLater) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class MakeWidgetHandler(IGadgets gadgets, IFlush flush) : IOperationHandler<MakeWidget, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MakeWidget operation, OperationContext context, CancellationToken ct)
    {
        gadgets.Add(new Widget(new WidgetId(context.NewId()), operation.Tenant, operation.Serial));
        await flush.FlushAsync(ct);
        if (operation.PinLater is { } code)
        {
            gadgets.Add(new Pin { Id = context.NewId(), Tenant = operation.Tenant, Code = code });
        }
        return Unit.Value;
    }
}

/// <summary>A widget the caller names, beside one keyed by an id its call makes: the caller's key refuses the repeat.</summary>
[Operation("probe.widget_pair", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record PairWidgets(string Tenant, Guid Widget) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PairWidgetsHandler(IGadgets gadgets) : IOperationHandler<PairWidgets, Unit>
{
    public Task<Result<Unit>> HandleAsync(PairWidgets operation, OperationContext context, CancellationToken ct)
    {
        gadgets.Add(new Widget(new WidgetId(operation.Widget), operation.Tenant, serial: null));
        gadgets.Add(new Widget(new WidgetId(context.NewId()), operation.Tenant, serial: null));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("probe.ticket_make", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record MakeTicket(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class MakeTicketHandler(IGadgets gadgets) : IOperationHandler<MakeTicket, Unit>
{
    public Task<Result<Unit>> HandleAsync(MakeTicket operation, OperationContext context, CancellationToken ct)
    {
        gadgets.Add(new Ticket(context.NewId(), operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
