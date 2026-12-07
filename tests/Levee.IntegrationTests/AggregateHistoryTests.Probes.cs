using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>Stops its caller's wait once the audit's writer has answered: after the last statement but before COMMIT.</summary>
internal sealed class StopAfterAudit(CancellationTokenSource caller) : DbCommandInterceptor
{
    public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("levee_audit_write", StringComparison.Ordinal))
        {
            await caller.CancelAsync();
        }
        return result;
    }
}

/// <summary>The audit, in the schema the alpha.1 installation test installs Levee in.</summary>
internal sealed class LegacyAuditDb(DbContextOptions<LegacyAuditDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit("review_legacy");
}

/// <summary>The audit, in the schema an upgrade test installs Levee in.</summary>
internal sealed class UpgradingAuditDb(DbContextOptions<UpgradingAuditDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit("history_upgrade");
}

/// <summary>The sample's notes, their table named with its schema.</summary>
internal sealed class QualifiedNotesDb(DbContextOptions<QualifiedNotesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable(SampleDbContext.NotesTable, "public");
            e.Property(n => n.Id).HasColumnName("id");
            e.Property(n => n.Tenant).HasColumnName("tenant");
            e.Property(n => n.Text).HasColumnName("text").HasConversion(SampleDbContext.TextColumn);
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
        });
    }
}

/// <summary>
/// Notes whose callbacks track roots inside the unit of work's save: one added as the save begins, before it writes; and,
/// once it has written, one attached as if read, or the written one removed.
/// </summary>
internal sealed class CallbackNotesDb : DbContext
{
    public CallbackNotesDb(DbContextOptions<CallbackNotesDb> options)
        : base(options)
    {
        SavingChanges += (_, _) =>
        {
            if (Companion is { } companion)
            {
                Companion = null;
                Add(companion);
            }
        };
        SavedChanges += (_, _) =>
        {
            if (Phantom is { } phantom)
            {
                Phantom = null;
                Attach(phantom);
            }
            if (Removing is { } removing)
            {
                Removing = null;
                Remove(removing);
            }
            if (Flushing is { } flushing)
            {
                Flushing = null;
                flushing.FlushAsync(default).GetAwaiter().GetResult();
            }
        };
    }

    public Note? Companion { get; set; }

    public Note? Phantom { get; set; }

    public Note? Removing { get; set; }

    public IFlush? Flushing { get; set; }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable(SampleDbContext.NotesTable);
            e.Property(n => n.Id).HasColumnName("id");
            e.Property(n => n.Tenant).HasColumnName("tenant");
            e.Property(n => n.Text).HasColumnName("text").HasConversion(SampleDbContext.TextColumn);
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
        });
    }
}

[Operation("probe.note_with_callbacks", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record NoteWithCallbacks(string Tenant, Guid Note, Guid Companion, Guid? Phantom, bool RemoveOnceWritten = false, bool FlushOnceWritten = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface ICallbackNotes : IRepository<Note>
{
    /// <summary>Adds <paramref name="note"/>, and has the context's callbacks track the others as it's saved.</summary>
    void Add(Note note, Note companion, Note? phantom, bool removeOnceWritten, bool flushOnceWritten);
}

[Adapter]
internal sealed class EfCallbackNotes(CallbackNotesDb db, IFlush flush) : ICallbackNotes
{
    public void Add(Note note, Note companion, Note? phantom, bool removeOnceWritten, bool flushOnceWritten)
    {
        db.Add(note);
        db.Companion = companion;
        db.Phantom = phantom;
        db.Removing = removeOnceWritten ? note : null;
        db.Flushing = flushOnceWritten ? flush : null;
    }
}

internal sealed class NoteWithCallbacksHandler(ICallbackNotes notes) : IOperationHandler<NoteWithCallbacks, Unit>
{
    public Task<Result<Unit>> HandleAsync(NoteWithCallbacks operation, OperationContext context, CancellationToken ct)
    {
        var text = NoteText.From("callback").Value;
        notes.Add(Note.Create(operation.Note, operation.Tenant, text, context.Now), Note.Create(operation.Companion, operation.Tenant, text, context.Now),
            operation.Phantom is { } phantom ? Note.Create(phantom, operation.Tenant, text, context.Now) : null, operation.RemoveOnceWritten,
            operation.FlushOnceWritten);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Writes a note, then its caller stops waiting, before the unit of work commits.</summary>
[Operation("probe.write_then_stop", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record WriteThenStop(string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteThenStopHandler(INotes notes, IFlush flush, CancellationTokenSource caller) : IOperationHandler<WriteThenStop, Unit>
{
    public async Task<Result<Unit>> HandleAsync(WriteThenStop operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From("stopped").Value, context.Now));
        await flush.FlushAsync(ct);
        await caller.CancelAsync();
        return Unit.Value;
    }
}

public sealed class Label(string name, string tenant) : IAggregateRoot
{
    public string Name { get; private set; } = name;

    public string Tenant { get; private set; } = tenant;
}

internal sealed class LabelsDb(DbContextOptions<LabelsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Label>(e =>
        {
            e.ToTable("labels");
            e.HasKey(l => l.Name);
            e.Property(l => l.Name).HasColumnName("name");
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
    }
}

[Operation("probe.label_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record PutLabel(string Tenant, string Name) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface ILabels : IRepository<Label>
{
    void Add(Label label);
}

[Adapter]
internal sealed class EfLabels(LabelsDb db) : ILabels
{
    public void Add(Label label) => db.Add(label);
}

internal sealed class PutLabelHandler(ILabels labels) : IOperationHandler<PutLabel, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutLabel operation, OperationContext context, CancellationToken ct)
    {
        labels.Add(new Label(operation.Name, operation.Tenant));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

public readonly record struct ShelfId(Guid Value);

public sealed class Shelf(ShelfId id, string tenant, string label) : IAggregateRoot
{
    public ShelfId Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public string Label { get; private set; } = label;

    public string? Note { get; private set; }

    public void Relabel(string label) => Label = label;

    public void Annotate(string note) => Note = note;
}

internal sealed class ShelvesDb(DbContextOptions<ShelvesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Shelf>(e =>
        {
            e.ToTable("shelves");
            e.Property(s => s.Id).HasColumnName("id").HasConversion(id => id.Value, value => new ShelfId(value));
            e.Property(s => s.Tenant).HasColumnName("tenant");
            e.Property(s => s.Label).HasColumnName("label");
            // Written as the shelf is put, and never after: a change to it marks the shelf changed with nothing to send.
            e.Property(s => s.Note).HasColumnName("note").Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
        });
    }
}

[Operation("probe.shelf_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record PutShelf(string Tenant, Guid Shelf, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.shelf_label", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record LabelShelf(string Tenant, Guid Shelf, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.shelf_note", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteShelf(string Tenant, Guid Shelf, string Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class NoteShelfHandler(IShelves shelves) : IOperationHandler<NoteShelf, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NoteShelf operation, OperationContext context, CancellationToken ct)
    {
        (await shelves.FindAsync(new ShelfId(operation.Shelf), ct)).Annotate(operation.Note);
        return Unit.Value;
    }
}

[Operation("probe.shelf_remove", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RemoveShelf(string Tenant, Guid Shelf) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.shelf_history", "member")]
public sealed record ShelfHistory(string Tenant, Guid Shelf) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface IShelves : IRepository<Shelf>
{
    void Add(Shelf shelf);

    Task<Shelf> FindAsync(ShelfId id, CancellationToken ct);

    void Remove(Shelf shelf);
}

[Adapter]
internal sealed class EfShelves(ShelvesDb db) : IShelves
{
    public void Add(Shelf shelf) => db.Add(shelf);

    public async Task<Shelf> FindAsync(ShelfId id, CancellationToken ct) => await db.Set<Shelf>().SingleAsync(s => s.Id == id, ct);

    public void Remove(Shelf shelf) => db.Remove(shelf);
}

internal sealed class PutShelfHandler(IShelves shelves) : IOperationHandler<PutShelf, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutShelf operation, OperationContext context, CancellationToken ct)
    {
        shelves.Add(new Shelf(new ShelfId(operation.Shelf), operation.Tenant, operation.Label));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class LabelShelfHandler(IShelves shelves) : IOperationHandler<LabelShelf, Unit>
{
    public async Task<Result<Unit>> HandleAsync(LabelShelf operation, OperationContext context, CancellationToken ct)
    {
        (await shelves.FindAsync(new ShelfId(operation.Shelf), ct)).Relabel(operation.Label);
        return Unit.Value;
    }
}

internal sealed class RemoveShelfHandler(IShelves shelves) : IOperationHandler<RemoveShelf, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemoveShelf operation, OperationContext context, CancellationToken ct)
    {
        shelves.Remove(await shelves.FindAsync(new ShelfId(operation.Shelf), ct));
        return Unit.Value;
    }
}

internal sealed class ShelfHistoryHandler(IAggregateHistory history) : IOperationHandler<ShelfHistory, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(ShelfHistory operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(new ShelfId(operation.Shelf), ct)).Select(c => c.Operation).ToList();
}

/// <summary>The commands a context sent, as text and parameters.</summary>
internal sealed class SentCommands : DbCommandInterceptor
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Text, IReadOnlyList<(string Name, object? Value)> Parameters)> Commands { get; } = new();

    public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
        CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue((command.CommandText, [.. command.Parameters.Cast<System.Data.Common.DbParameter>().Select(p => (p.ParameterName, (object?)p.Value))]));
        return ValueTask.FromResult(result);
    }
}

public readonly record struct CounterId(int Value);

public sealed class Counter(string tenant, string label) : IAggregateRoot
{
    public CounterId Id { get; private set; }

    public string Tenant { get; private set; } = tenant;

    public string Label { get; private set; } = label;

    public void Relabel(string label) => Label = label;
}

/// <summary>Counters keyed by a typed id over a store-generated integer, its column spelled as a hand-written mapping might.</summary>
internal sealed class CountersDb(DbContextOptions<CountersDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Counter>(e =>
        {
            e.ToTable("counters");
            e.Property(c => c.Id).HasColumnName("id").HasColumnType("INTEGER").HasConversion(id => id.Value, value => new CounterId(value)).ValueGeneratedOnAdd();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Label).HasColumnName("label");
        });
    }
}

public interface ICounters : IRepository<Counter>
{
    void Add(Counter counter);

    Task<Counter> FindAsync(CounterId id, CancellationToken ct);
}

[Adapter]
internal sealed class EfCounters(CountersDb db) : ICounters
{
    public void Add(Counter counter) => db.Add(counter);

    public async Task<Counter> FindAsync(CounterId id, CancellationToken ct) => await db.Set<Counter>().SingleAsync(c => c.Id == id, ct);
}

[Operation("probe.counter_put", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record PutCounter(string Tenant, string Label) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.counter_label", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record LabelCounter(string Tenant, int Counter, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.counter_history", "member")]
public sealed record CounterHistory(string Tenant, int Counter) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PutCounterHandler(ICounters counters, IFlush flush) : IOperationHandler<PutCounter, int>
{
    public async Task<Result<int>> HandleAsync(PutCounter operation, OperationContext context, CancellationToken ct)
    {
        var counter = new Counter(operation.Tenant, operation.Label);
        counters.Add(counter);
        await flush.FlushAsync(ct);
        return counter.Id.Value;
    }
}

internal sealed class LabelCounterHandler(ICounters counters) : IOperationHandler<LabelCounter, Unit>
{
    public async Task<Result<Unit>> HandleAsync(LabelCounter operation, OperationContext context, CancellationToken ct)
    {
        (await counters.FindAsync(new CounterId(operation.Counter), ct)).Relabel(operation.Label);
        return Unit.Value;
    }
}

internal sealed class CounterHistoryHandler(IAggregateHistory history) : IOperationHandler<CounterHistory, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(CounterHistory operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(new CounterId(operation.Counter), ct)).Select(c => c.Operation).ToList();
}

public sealed class Tally(Guid id, string tenant, string label) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;

    public string Label { get; private set; } = label;

    public void Relabel(string label) => Label = label;
}

/// <summary>Tallies in a context that leaves detecting changes to the app, as a bulk importer's might.</summary>
internal sealed class ManualTalliesDb : DbContext
{
    public ManualTalliesDb(DbContextOptions<ManualTalliesDb> options)
        : base(options) => ChangeTracker.AutoDetectChangesEnabled = false;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Tally>(e =>
        {
            e.ToTable("tallies");
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Label).HasColumnName("label");
        });
    }
}

public interface ITallies : IRepository<Tally>
{
    void Add(Tally tally);

    Task<Tally> FindAsync(Guid id, CancellationToken ct);
}

[Adapter]
internal sealed class EfTallies(ManualTalliesDb db) : ITallies
{
    public void Add(Tally tally) => db.Add(tally);

    public async Task<Tally> FindAsync(Guid id, CancellationToken ct) => await db.Set<Tally>().SingleAsync(t => t.Id == id, ct);
}

[Operation("probe.tally_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record PutTally(string Tenant, Guid Tally, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.tally_label", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record LabelTally(string Tenant, Guid Tally, string Label) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PutTallyHandler(ITallies tallies) : IOperationHandler<PutTally, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutTally operation, OperationContext context, CancellationToken ct)
    {
        tallies.Add(new Tally(operation.Tally, operation.Tenant, operation.Label));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class LabelTallyHandler(ITallies tallies) : IOperationHandler<LabelTally, Unit>
{
    public async Task<Result<Unit>> HandleAsync(LabelTally operation, OperationContext context, CancellationToken ct)
    {
        (await tallies.FindAsync(operation.Tally, ct)).Relabel(operation.Label);
        return Unit.Value;
    }
}

/// <summary>Tallies in a context that turned EF's automatic savepoints off, and one that flushes as it detects changes.</summary>
internal sealed class SavepointTalliesDb : DbContext
{
    public SavepointTalliesDb(DbContextOptions<SavepointTalliesDb> options)
        : base(options)
    {
        Database.AutoSavepointsEnabled = false;
        ChangeTracker.DetectedAllChanges += (_, _) =>
        {
            if (Flushing is { } flushing)
            {
                Flushing = null;
                flushing.FlushAsync(default).GetAwaiter().GetResult();
            }
        };
    }

    public IFlush? Flushing { get; set; }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Tally>(e =>
        {
            e.ToTable("tallies");
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Label).HasColumnName("label");
        });
    }
}

public interface ISavepointTallies : IRepository<Tally>
{
    Task InsertRawAsync(Guid id, string tenant, string label, CancellationToken ct);

    Task<Tally> FindAsync(Guid id, CancellationToken ct);

    void FlushAsItDetects();
}

[Adapter]
internal sealed class EfSavepointTallies(SavepointTalliesDb db, IFlush flush) : ISavepointTallies
{
    public Task InsertRawAsync(Guid id, string tenant, string label, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into tallies (id, tenant, label) values ({id}, {tenant}, {label})", ct);

    public async Task<Tally> FindAsync(Guid id, CancellationToken ct) => await db.Set<Tally>().SingleAsync(t => t.Id == id, ct);

    public void FlushAsItDetects() => db.Flushing = flush;
}

/// <summary>Inserts a tally by raw SQL, then relabels it through the tracker, in one transaction; optionally flushing as changes are detected.</summary>
[Operation("probe.tally_insert_relabel", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record InsertThenRelabelTally(string Tenant, Guid Tally, bool FlushAsItDetects = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class InsertThenRelabelTallyHandler(ISavepointTallies tallies) : IOperationHandler<InsertThenRelabelTally, Unit>
{
    public async Task<Result<Unit>> HandleAsync(InsertThenRelabelTally operation, OperationContext context, CancellationToken ct)
    {
        await tallies.InsertRawAsync(operation.Tally, operation.Tenant, "raw", ct);
        (await tallies.FindAsync(operation.Tally, ct)).Relabel("tracked");
        if (operation.FlushAsItDetects)
        {
            tallies.FlushAsItDetects();
        }
        return Unit.Value;
    }
}

/// <summary>Tallies whose change-detection callback, armed once a save has written, flushes and swallows what that answers.</summary>
internal sealed class LateFlushTalliesDb : DbContext
{
    public LateFlushTalliesDb(DbContextOptions<LateFlushTalliesDb> options)
        : base(options)
    {
        SavedChanges += (_, _) => Armed = Flushing is not null;
        ChangeTracker.DetectedAllChanges += (_, _) =>
        {
            if (Armed && Flushing is { } flushing)
            {
                (Armed, Flushing) = (false, null);
                try
                {
                    flushing.FlushAsync(default).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException)
                {
                    // What a careless callback does: the refusal is swallowed.
                }
            }
        };
    }

    public IFlush? Flushing { get; set; }

    private bool Armed { get; set; }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Tally>(e =>
        {
            e.ToTable("tallies");
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Label).HasColumnName("label");
        });
    }
}

public interface ILateFlushTallies : IRepository<Tally>
{
    void Add(Tally tally);

    /// <summary>Arms the context's callback to flush, and swallow its refusal, as the next save's bookkeeping detects changes.</summary>
    void FlushLate();
}

[Adapter]
internal sealed class EfLateFlushTallies(LateFlushTalliesDb db, IFlush flush) : ILateFlushTallies
{
    public void Add(Tally tally) => db.Add(tally);

    public void FlushLate() => db.Flushing = flush;
}

/// <summary>Adds a tally, flushes with the late callback armed, and notes whether its own flush answered.</summary>
[Operation("probe.tally_late_flush", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record LateFlushTally(string Tenant, Guid Tally) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class LateFlushTallyHandler(ILateFlushTallies tallies, IFlush flush) : IOperationHandler<LateFlushTally, Unit>
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> FlushAnswered = new();

    public async Task<Result<Unit>> HandleAsync(LateFlushTally operation, OperationContext context, CancellationToken ct)
    {
        tallies.Add(new Tally(operation.Tally, operation.Tenant, "late"));
        tallies.FlushLate();
        await flush.FlushAsync(ct);
        FlushAnswered[operation.Tally] = true;
        return Unit.Value;
    }
}
