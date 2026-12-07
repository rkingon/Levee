using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Application;

namespace Levee.IntegrationTests;

/// <summary>Two calls that meet here have both read before either writes.</summary>
internal static class Overlap
{
    private static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Both, int[] Arrived)> Gates = new();

    public static async Task MeetAsync(Guid key, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(key, _ => (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), [0]));
        if (Interlocked.Increment(ref gate.Arrived[0]) == 2)
        {
            gate.Both.SetResult();
        }
        await gate.Both.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }
}

/// <summary>An edit with no expected version, held until another has read the same note.</summary>
[Operation("probe.edit_held", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditHeld(string Tenant, Guid Id, string Text) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EditHeldHandler(INotes notes, IFlush flush) : IOperationHandler<EditHeld, string>
{
    public async Task<Result<string>> HandleAsync(EditHeld operation, OperationContext context, CancellationToken ct)
    {
        var note = (await notes.FindAsync(operation.Id, ct))!;
        await Overlap.MeetAsync(operation.Id, ct);
        note.Edit(Sample.Domain.NoteText.From(operation.Text).Value);
        await flush.FlushAsync(ct);
        return note.Text.Value;
    }
}

public sealed class Order : IAggregateRoot
{
    private readonly List<OrderLine> _lines = [];

    private Order(Guid id, string tenant)
    {
        Id = id;
        Tenant = tenant;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    /// <summary>On the order's own row, so a change to one is a write of the order.</summary>
    public IReadOnlyList<OrderLine> Lines => _lines;

    public string? Label { get; private set; }

    public static Order Open(Guid id, string tenant) => new(id, tenant);

    public void Name(string label) => Label = label;

    public void Add(Guid line, int amount) => _lines.Add(new OrderLine(line, amount));

    public void Take(Order from, Guid line)
    {
        var taken = from._lines.Single(l => l.Id == line);
        from._lines.Remove(taken);
        _lines.Add(taken);
    }
}

public sealed record OrderLine(Guid Id, int Amount);

internal class OrdersDb : DbContext
{
    public OrdersDb(DbContextOptions<OrdersDb> options)
        : base(options)
    {
        SavingChanges += (_, _) =>
        {
            if (Alongside is { } other)
            {
                Alongside = null;
                other.Add(Guid.CreateVersion7(), 1);
            }
            if (Opening is { } opened)
            {
                Opening = null;
                Add(opened);
            }
            if (Removing is { } removed)
            {
                Removing = null;
                Remove(Set<Order>().Single(o => o.Id == removed));
            }
        };
        SavedChanges += (_, _) =>
        {
            if (Echo is { } echo)
            {
                Echo = null;
                echo.Order.Add(echo.Line, 1);
                try
                {
                    SaveChanges();
                }
                catch (InvalidOperationException)
                {
                    // Caught, as a callback that means well would: the operation must fail all the same.
                }
            }
        };
    }

    /// <summary>A line a callback adds and saves after the unit of work's own save: a save inside a save.</summary>
    public (Order Order, Guid Line)? Echo { get; set; }

    /// <summary>An order a callback adds a line to as the next save begins, beside whatever the save writes.</summary>
    public Order? Alongside { get; set; }

    /// <summary>An order a callback opens as the next save begins, beside whatever the save writes.</summary>
    public Order? Opening { get; set; }

    /// <summary>An order a callback loads and removes as the next save begins, beside whatever the save writes.</summary>
    public Guid? Removing { get; set; }

    protected OrdersDb(DbContextOptions options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("orders");
            e.Property(o => o.Id).HasColumnName("id");
            e.Property(o => o.Tenant).HasColumnName("tenant");
            e.Property(o => o.Label).HasColumnName("label");
            // The private list is what's mapped; what the order shows is a read-only view of it.
            e.Ignore(o => o.Lines);
            e.ComplexCollection<List<OrderLine>, OrderLine>("_lines", l => l.ToJson("lines"));
        });
    }
}

/// <summary>Its root versioned by a token of the app's own, which nothing but the app moves.</summary>
internal sealed class StampedOrdersDb(DbContextOptions<StampedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().Property<string>("Stamp").IsConcurrencyToken();
    }
}

/// <summary>Notes with every column renamed snake_case in the model, the version too, as an app's naming pass might.</summary>
internal sealed class RenamedVersionNotesDb(DbContextOptions<RenamedVersionNotesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Sample.Domain.Note>().ToTable(SampleDbContext.NotesTable).Property(n => n.Text).HasConversion(SampleDbContext.TextColumn);
        foreach (var property in modelBuilder.Entity<Sample.Domain.Note>().Metadata.GetProperties())
        {
            property.SetColumnName(SnakeCaseColumns.Snake(property.Name));
        }
    }
}

/// <summary>Notes named by a naming convention the app adds after Levee's.</summary>
internal sealed class SnakeCaseNotesDb(DbContextOptions<SnakeCaseNotesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddLeveeConventions();
        configurationBuilder.Conventions.Add(_ => new SnakeCaseColumns());
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Sample.Domain.Note>().ToTable(SampleDbContext.NotesTable).Property(n => n.Text).HasConversion(SampleDbContext.TextColumn);
        // Start holds every versioned operation to a root of the context, PromoteVersioned's team among them.
        modelBuilder.Entity<Sample.Domain.Team>(e =>
        {
            e.ToTable(SampleDbContext.TeamsTable);
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new Sample.Domain.TeamId(value));
            e.Ignore(t => t.Members);
        });
    }
}

/// <summary>Every Note column snake_case, at a convention's precedence, as a naming package's convention renames them.</summary>
internal sealed class SnakeCaseColumns : Microsoft.EntityFrameworkCore.Metadata.Conventions.IModelFinalizingConvention
{
    public static string Snake(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));

    public void ProcessModelFinalizing(Microsoft.EntityFrameworkCore.Metadata.Builders.IConventionModelBuilder modelBuilder,
        Microsoft.EntityFrameworkCore.Metadata.Conventions.IConventionContext<Microsoft.EntityFrameworkCore.Metadata.Builders.IConventionModelBuilder> context)
    {
        foreach (var property in modelBuilder.Metadata.FindEntityType(typeof(Sample.Domain.Note))!.GetProperties())
        {
            property.Builder.HasColumnName(Snake(property.Name));
        }
    }
}

/// <summary>Its root held by a uint token of the app's own, without Levee's conventions.</summary>
internal sealed class RevisedOrdersDb(DbContextOptions<RevisedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().Property<uint>("Revision").IsConcurrencyToken();
    }
}

internal sealed class UnversionedOrdersDb(DbContextOptions<UnversionedOrdersDb> options) : OrdersDb(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }
}

[Operation("probe.order_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenOrder(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Adds a line, held until another has read the same order.</summary>
[Operation("probe.order_add_line_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record AddLineHeld(string Tenant, Guid Order, int Amount) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.order_add_line", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record AddLine(string Tenant, Guid Order, Guid Line) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.order_move_line", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record MoveLine(string Tenant, Guid From, Guid To, Guid Line) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Adds a line and opens an order whose id is taken, catches the save's refusal, lets go of both, and goes on as if it had written.</summary>
[Operation("probe.order_add_line_caught", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record AddLineCaught(string Tenant, Guid Order, Guid Taken) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineCaughtHandler(IOrders orders) : IOperationHandler<AddLineCaught, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineCaught operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.Add(Order.Open(operation.Taken, operation.Tenant));
        try
        {
            await orders.SaveAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Swallowed, and both let go of: the commit has nothing left to write.
            orders.Forget();
        }
        return Unit.Value;
    }
}

[Operation("probe.order_remove", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RemoveOrder(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RemoveOrderHandler(IOrders orders) : IOperationHandler<RemoveOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemoveOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Remove(await orders.FindAsync(operation.Order, ct));
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback opens another order.</summary>
[Operation("probe.order_add_line_opening", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineOpening(string Tenant, Guid Order, Guid Opened, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineOpeningHandler(IOrders orders) : IOperationHandler<AddLineOpening, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineOpening operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.OpenAlongside(operation.Opened, operation.Tenant);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback removes another order.</summary>
[Operation("probe.order_add_line_removing", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineRemoving(string Tenant, Guid Order, Guid Removed, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineRemovingHandler(IOrders orders) : IOperationHandler<AddLineRemoving, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineRemoving operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.RemoveAlongside(operation.Removed);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to a version, names its order.</summary>
[Operation("probe.order_name", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NameOrder(string Tenant, Guid Order, string Label, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class NameOrderHandler(IOrders orders) : IOperationHandler<NameOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NameOrder operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Name(operation.Label);
        return Unit.Value;
    }
}

/// <summary>Held to a version, removes its order, then opens one with the same id in its place.</summary>
[Operation("probe.order_replace", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplaceOrder(string Tenant, Guid Order, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class ReplaceOrderHandler(IOrders orders) : IOperationHandler<ReplaceOrder, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReplaceOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Remove(await orders.FindAsync(operation.Order, ct));
        await orders.SaveAsync(ct);
        orders.Add(Order.Open(operation.Order, operation.Tenant));
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one order's version, adds a line to it while the context's callback adds one to another.</summary>
[Operation("probe.order_add_line_alongside", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineAlongside(string Tenant, Guid Order, Guid Other, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineAlongsideHandler(IOrders orders) : IOperationHandler<AddLineAlongside, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineAlongside operation, OperationContext context, CancellationToken ct)
    {
        orders.ChangeAlongside(await orders.FindAsync(operation.Other, ct));
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Adds a line and saves through EF itself.</summary>
[Operation("probe.order_add_line_saved_itself", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineSavedItself(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineSavedItselfHandler(IOrders orders) : IOperationHandler<AddLineSavedItself, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineSavedItself operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await orders.SaveItselfAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Adds a line and saves, while the context's callback saves another inside that save.</summary>
[Operation("probe.order_add_line_echoed", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record AddLineEchoed(string Tenant, Guid Order) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AddLineEchoedHandler(IOrders orders) : IOperationHandler<AddLineEchoed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineEchoed operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        orders.EchoOnSave(operation.Order, context.NewId());
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

/// <summary>Held to one note's version, then edits that note and another, saving between.</summary>
[Operation("probe.edit_two", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditTwo(string Tenant, Guid First, Guid Second, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => First;
}

internal sealed class EditTwoHandler(INotes notes, IFlush flush) : IOperationHandler<EditTwo, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EditTwo operation, OperationContext context, CancellationToken ct)
    {
        (await notes.FindAsync(operation.First, ct))!.Edit(Sample.Domain.NoteText.From("first, edited").Value);
        await flush.FlushAsync(ct);
        (await notes.FindAsync(operation.Second, ct))!.Edit(Sample.Domain.NoteText.From("second, edited").Value);
        await flush.FlushAsync(ct);
        return Unit.Value;
    }
}

internal sealed class AddLineHandler(IOrders orders) : IOperationHandler<AddLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLine operation, OperationContext context, CancellationToken ct)
    {
        (await orders.FindAsync(operation.Order, ct)).Add(operation.Line, 1);
        return Unit.Value;
    }
}

internal sealed class MoveLineHandler(IOrders orders) : IOperationHandler<MoveLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MoveLine operation, OperationContext context, CancellationToken ct)
    {
        var from = await orders.FindAsync(operation.From, ct);
        (await orders.FindAsync(operation.To, ct)).Take(from, operation.Line);
        return Unit.Value;
    }
}

public interface IOrders : IRepository<Order>
{
    void Add(Order order);

    Task<Order> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Reads an order without tracking it.</summary>
    Task<Order> ReadAsync(Guid id, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    /// <summary>Lets go of what's loaded, as a repository that reads afresh would.</summary>
    void Forget();

    /// <summary>Saves through EF itself, around the unit of work: what LEVEE004 refuses the spelling of.</summary>
    Task SaveItselfAsync(CancellationToken ct);

    /// <summary>Has the context's own callback add a line to an order and save it, once the next save is written.</summary>
    void EchoOnSave(Guid order, Guid line);

    /// <summary>Has the context's own callback add a line to a loaded order as the next save begins.</summary>
    void ChangeAlongside(Order order);

    void Remove(Order order);

    /// <summary>Has the context's own callback open an order as the next save begins.</summary>
    void OpenAlongside(Guid id, string tenant);

    /// <summary>Has the context's own callback load and remove an order as the next save begins.</summary>
    void RemoveAlongside(Guid id);

}

[Adapter]
internal sealed class EfOrders(OrdersDb db, IFlush flush) : IOrders
{
    public void Add(Order order) => db.Add(order);

    public Task<Order> FindAsync(Guid id, CancellationToken ct) => db.Set<Order>().SingleAsync(o => o.Id == id, ct);

    public Task<Order> ReadAsync(Guid id, CancellationToken ct) => db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == id, ct);

    public Task SaveAsync(CancellationToken ct) => flush.FlushAsync(ct);

    public void Forget() => db.ChangeTracker.Clear();

    public Task SaveItselfAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public void EchoOnSave(Guid order, Guid line) => db.Echo = (db.Set<Order>().Local.Single(o => o.Id == order), line);

    public void ChangeAlongside(Order order) => db.Alongside = order;

    public void Remove(Order order) => db.Remove(order);

    public void OpenAlongside(Guid id, string tenant) => db.Opening = Order.Open(id, tenant);

    public void RemoveAlongside(Guid id) => db.Removing = id;

}

/// <summary>Another transaction's write to an order, committed once a handler has loaded it at the version its caller saw.</summary>
internal static class Competing
{
    public static readonly ConcurrentDictionary<Guid, Func<Task>> Writes = new();

    public static Task WriteAsync(Guid order) => Writes.TryRemove(order, out var write) ? write() : Task.CompletedTask;
}

/// <summary>Held to a version, adds a line and saves; then, as <see cref="Again"/> says, saves again after a failed save, or reloads and adds another.</summary>
[Operation("probe.order_add_line_versioned", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineVersioned(string Tenant, Guid Order, uint Version, string Again) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineVersionedHandler(IOrders orders) : IOperationHandler<AddLineVersioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineVersioned operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Again == "caught at load")
        {
            try
            {
                await orders.FindAsync(operation.Order, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Caught, and let go of: the commit must still refuse what the load refused.
                orders.Forget();
            }
            return Unit.Value;
        }
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        await Competing.WriteAsync(operation.Order);
        if (operation.Again is "after a failed save" or "reloaded after a failed save")
        {
            try
            {
                await orders.SaveAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Caught, and gone on from: the commit must still refuse what this save refused.
            }
            if (operation.Again == "reloaded after a failed save")
            {
                orders.Forget();
                await orders.FindAsync(operation.Order, ct);
                await orders.SaveAsync(ct);
            }
            return Unit.Value;
        }
        await orders.SaveAsync(ct);
        orders.Forget();
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 2);
        await orders.SaveAsync(ct);
        return Unit.Value;
    }
}

internal sealed class OpenOrderHandler(IOrders orders) : IOperationHandler<OpenOrder, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenOrder operation, OperationContext context, CancellationToken ct)
    {
        orders.Add(Order.Open(operation.Id, operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class AddLineHeldHandler(IOrders orders) : IOperationHandler<AddLineHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineHeld operation, OperationContext context, CancellationToken ct)
    {
        var order = await orders.FindAsync(operation.Order, ct);
        await Overlap.MeetAsync(operation.Order, ct);
        order.Add(context.NewId(), operation.Amount);
        return Unit.Value;
    }
}

/// <summary>A pallet refers to its yard by a key alone: no navigation, restricted, and still inserted after it.</summary>
internal sealed class YardsDb(DbContextOptions<YardsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Yard>(e =>
        {
            e.ToTable("yards");
            e.Property(y => y.Id).HasColumnName("id");
            e.Property(y => y.Tenant).HasColumnName("tenant");
        });
        modelBuilder.Entity<Pallet>(e =>
        {
            e.ToTable("pallets");
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Tenant).HasColumnName("tenant");
            e.Property(p => p.YardId).HasColumnName("yard_id");
            e.HasOne<Yard>().WithMany().HasForeignKey(p => p.YardId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class Yard(Guid id, string tenant) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;
}

public sealed class Pallet(Guid id, string tenant, Guid yardId) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public Guid YardId { get; private set; } = yardId;
}

/// <summary>Opens a yard with a pallet in it, the pallet added first.</summary>
[Operation("probe.yard_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenYard(string Tenant, Guid Yard, Guid Pallet) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface IYards : IRepository<Yard>
{
    void Add(Yard yard);
}

public interface IPallets : IRepository<Pallet>
{
    void Add(Pallet pallet);
}

[Adapter]
internal sealed class EfYards(YardsDb db) : IYards
{
    public void Add(Yard yard) => db.Add(yard);
}

[Adapter]
internal sealed class EfPallets(YardsDb db) : IPallets
{
    public void Add(Pallet pallet) => db.Add(pallet);
}

internal sealed class OpenYardHandler(IYards yards, IPallets pallets) : IOperationHandler<OpenYard, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenYard operation, OperationContext context, CancellationToken ct)
    {
        pallets.Add(new Pallet(operation.Pallet, operation.Tenant, operation.Yard));
        yards.Add(new Yard(operation.Yard, operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Prices a line with a vendor once it has loaded the order, then adds it.</summary>
[Operation("probe.order_price_line", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PriceLine(string Tenant, Guid Order, uint Version, bool Untracked = false) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

[Port]
public interface IPartsVendor
{
    Task<int> PriceAsync(Guid order, CancellationToken ct);
}

/// <summary>A paid call, counted per order.</summary>
[Adapter]
internal sealed class CountingVendor : IPartsVendor
{
    private static readonly ConcurrentDictionary<Guid, int> Priced = new();

    public static int Calls(Guid order) => Priced.GetValueOrDefault(order);

    public Task<int> PriceAsync(Guid order, CancellationToken ct) => Task.FromResult(Priced.AddOrUpdate(order, 1, (_, n) => n + 1));
}

internal sealed class PriceLineHandler(IOrders orders, IPartsVendor vendor) : IOperationHandler<PriceLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PriceLine operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Untracked)
        {
            // Read only, to price: what's held is the load, whatever follows it.
            await orders.ReadAsync(operation.Order, ct);
            await vendor.PriceAsync(operation.Order, ct);
            return Unit.Value;
        }
        var order = await orders.FindAsync(operation.Order, ct);
        order.Add(context.NewId(), await vendor.PriceAsync(operation.Order, ct));
        return Unit.Value;
    }
}

/// <summary>Reads one order, then adds a line to the one it names.</summary>
[Operation("probe.order_add_line_after_reading", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineAfterReading(string Tenant, Guid Read, Guid Order, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineAfterReadingHandler(IOrders orders) : IOperationHandler<AddLineAfterReading, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineAfterReading operation, OperationContext context, CancellationToken ct)
    {
        await orders.FindAsync(operation.Read, ct);
        (await orders.FindAsync(operation.Order, ct)).Add(context.NewId(), 1);
        return Unit.Value;
    }
}

/// <summary>Held to a version, adds a line once another has loaded the same order.</summary>
[Operation("probe.order_add_line_held_at", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddLineHeldAt(string Tenant, Guid Order, int Amount, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Order;
}

internal sealed class AddLineHeldAtHandler(IOrders orders) : IOperationHandler<AddLineHeldAt, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddLineHeldAt operation, OperationContext context, CancellationToken ct)
    {
        var order = await orders.FindAsync(operation.Order, ct);
        await Overlap.MeetAsync(operation.Order, ct);
        order.Add(context.NewId(), operation.Amount);
        return Unit.Value;
    }
}
