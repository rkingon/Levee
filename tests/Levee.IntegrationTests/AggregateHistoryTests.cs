using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed class AggregateHistoryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build<TContext>(Action<IServiceCollection>? more = null)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        more?.Invoke(builder.Services);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static string Named(string table, object id) => $$"""[{"schema":"public","table":"{{table}}","id":"{{id}}"}]""";

    private async Task TableAsync(string name, string columns)
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", name) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {name} ({columns});
                {LeveeSchema.Isolation(name, "tenant")}
                """);
        }
    }

    [Fact]
    public async Task A_notes_history_names_who_changed_it_and_through_which_operation()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var grace = new Member($"grace@{tenant}", tenant);
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        var edited = (await dispatcher.SendAsync(new EditNote(note.Id, tenant, "second", note.Version), grace, Ct)).Value;
        // Refused before anything commits: a stale edit, and one the handler turns down.
        Assert.Equal(LeveeErrors.Stale, (await dispatcher.SendAsync(new EditNote(note.Id, tenant, "third", note.Version), ada, Ct)).Error?.Code);
        Assert.Equal("note.banned", (await dispatcher.SendAsync(new EditNote(note.Id, tenant, "spam", edited.Version), ada, Ct)).Error?.Code);

        var history = await dispatcher.SendAsync(new NoteHistory(note.Id, tenant), ada, Ct);

        Assert.True(history.IsSuccess, history.Error?.Message);
        Assert.Equal([("notes.create", ada.Subject), ("notes.edit", grace.Subject)], history.Value.Select(c => (c.Operation, c.Subject)));
    }

    [Fact]
    public async Task History_is_oldest_first_and_one_time_is_ordered_by_record()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();
        // Two versions made in one millisecond aren't ordered, so the tie is broken by ids written out.
        var (first, second) = (Guid.Parse("00000000-0000-7000-8000-000000000001"), Guid.Parse("00000000-0000-7000-8000-000000000002"));
        // Kept in the reverse of the order they're read in, so a read in the table's own order answers them backwards.
        foreach (var (id, at, operation) in new[] { (Guid.CreateVersion7(), "2030-01-02", "op.third"), (second, "2030-01-01", "op.second"), (first, "2030-01-01", "op.first") })
        {
            await postgres.ExecuteAsync($"""
                insert into levee_audit (id, at, scope, subject, operation, input, aggregates)
                values ('{id}', '{at}', '{tenant}', '{ada.Subject}', '{operation}', '{"{}"}', '{Named("notes", note)}')
                """);
        }

        var history = await dispatcher.SendAsync(new NoteHistory(note, tenant), ada, Ct);

        Assert.Equal(["op.first", "op.second", "op.third"], history.Value.Select(c => c.Operation));
    }

    [Fact]
    public async Task Another_tenant_reads_no_history_of_a_note_it_cant_see()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (elsewhere, eve) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;

        var theirs = await dispatcher.SendAsync(new NoteHistory(note.Id, elsewhere), eve, Ct);

        Assert.True(theirs.IsSuccess, theirs.Error?.Message);
        Assert.Empty(theirs.Value);
        Assert.Single((await dispatcher.SendAsync(new NoteHistory(note.Id, tenant), ada, Ct)).Value);
    }

    [Fact]
    public async Task A_table_named_with_its_schema_and_without_is_one_aggregate()
    {
        var (tenant, ada) = NewTenant();
        Guid note;
        using (var unqualified = Build<SampleDbContext>())
        {
            note = (await unqualified.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value.Id;
        }
        using var qualified = Build<QualifiedNotesDb>();

        var history = await qualified.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteHistory(note, tenant), ada, Ct);

        Assert.Equal(["notes.create"], history.Value.Select(c => c.Operation));
    }

    [Fact]
    public async Task A_typed_id_reads_the_history_of_its_root_created_changed_and_removed()
    {
        await TableAsync("shelves", "id uuid primary key, tenant text not null, label text not null");
        using var host = Build<ShelvesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (shelf, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.True((await dispatcher.SendAsync(new PutShelf(tenant, shelf, "a"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutShelf(tenant, other, "b"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LabelShelf(tenant, shelf, "c"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new RemoveShelf(tenant, shelf), ada, Ct)).IsSuccess);

        var history = await dispatcher.SendAsync(new ShelfHistory(tenant, shelf), ada, Ct);

        Assert.True(history.IsSuccess, history.Error?.Message);
        Assert.Equal(["probe.shelf_put", "probe.shelf_label", "probe.shelf_remove"], history.Value);
        // As stored: the typed id's own value, under its root's table.
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where aggregates @> $1::jsonb and operation = 'probe.shelf_label'",
            Named("shelves", shelf)));
    }

    [Fact]
    public async Task One_write_of_two_aggregates_records_both()
    {
        await TableAsync("yards", "id uuid primary key, tenant text not null");
        await TableAsync("pallets", "id uuid primary key, tenant text not null, yard_id uuid not null references yards (id)");
        using var host = Build<YardsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (yard, pallet) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.True((await dispatcher.SendAsync(new OpenYard(tenant, yard, pallet), ada, Ct)).IsSuccess);

        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and aggregates @> $2::jsonb and aggregates @> $3::jsonb",
            tenant, Named("yards", yard), Named("pallets", pallet)));
    }

    [Fact]
    public async Task What_a_save_wrote_is_the_stores_to_say_a_callbacks_included()
    {
        using var host = Build<CallbackNotesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (note, companion, phantom) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        var written = await dispatcher.SendAsync(new NoteWithCallbacks(tenant, note, companion, phantom), ada, Ct);

        Assert.True(written.IsSuccess, written.Error?.Message);
        // The companion a callback added as the save began is written; the phantom one added and let go after it isn't.
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where id = $1", companion));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", phantom));
        Assert.Equal(2, await postgres.CountAsync("select jsonb_array_length(aggregates)::bigint from levee_audit where scope = $1", tenant));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and aggregates @> $2::jsonb and aggregates @> $3::jsonb",
            tenant, Named("notes", note), Named("notes", companion)));
    }

    [Fact]
    public async Task A_caller_who_stops_waiting_before_the_commit_leaves_nothing_written()
    {
        var stop = new CancellationTokenSource();
        using var host = Build<SampleDbContext>(s => s.AddSingleton(stop));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.SendAsync(new WriteThenStop(tenant, note), ada, stop.Token));

        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1", tenant));
    }

    [Fact]
    public async Task A_root_keyed_by_text_is_audited_unnamed_and_its_history_refused()
    {
        await TableAsync("labels", "name text primary key, tenant text not null");
        using var host = Build<LabelsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        Assert.True((await dispatcher.SendAsync(new PutLabel(tenant, $"ada@{tenant}"), ada, Ct)).IsSuccess);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Resolve(host).OfAsync($"ada@{tenant}", Ct));

        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and aggregates = '[]'", tenant));
        Assert.StartsWith("Label is keyed by a String that isn't a uuid or an integer as stored, so its changes aren't named in the audit and its history isn't kept. "
            + "Fix: key it by a typed id in Kernel over a Guid", refused.Message, StringComparison.Ordinal);
    }

    private static IAggregateHistory Resolve(IHost host) => host.Services.CreateScope().ServiceProvider.GetRequiredService<IAggregateHistory>();

    [Fact]
    public async Task An_id_that_keys_two_roots_is_refused_with_the_fix()
    {
        using var host = Build<YardsDb>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Resolve(host).OfAsync(Guid.CreateVersion7(), Ct));

        Assert.StartsWith("A Guid keys Pallet and Yard in YardsDb, so whose history to read can't be told. Fix: key each root by an id of its own type",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_id_that_is_part_of_a_composite_key_is_refused_with_the_fix()
    {
        using var host = Build<PairsDb>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Resolve(host).OfAsync(Guid.CreateVersion7(), Ct));

        Assert.StartsWith("A Guid is one part of Pair's composite key (Left, Right), which one id can't name, so its history isn't kept. Fix: key Pair by one id",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_id_that_keys_no_root_is_refused_with_the_fix()
    {
        using var host = Build<SampleDbContext>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Resolve(host).OfAsync(new ShelfId(Guid.CreateVersion7()), Ct));

        Assert.StartsWith("No aggregate root in SampleDbContext is keyed by a ShelfId, so there's no history to read by one. Fix: read it by the type of the root's key",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_runtime_role_may_write_the_audit()
    {
        await postgres.ExecuteAsync("create role audit_bystander login password 'audit'; grant usage on schema public to audit_bystander;");

        foreach (var writer in new[] { "public.levee_audit_write(uuid, text, text, text, jsonb)", "public.levee_audit_write(uuid, text, text, text, jsonb, jsonb)" })
        {
            Assert.Equal("False", await postgres.TextAsync("select has_function_privilege('audit_bystander', $1, 'execute')", writer));
            Assert.Equal("True", await postgres.TextAsync("select has_function_privilege('app', $1, 'execute')", writer));
        }
    }

    [Fact]
    public async Task An_installation_from_before_alpha5_keeps_auditing_through_its_upgrade()
    {
        const string schema = "history_upgrade";
        await postgres.ExecuteAsync($"""
            create role history_upgrade_app login password 'audit';
            create schema {schema};
            {LeveeSchema.Create(schema)}
            alter table {schema}.levee_audit drop column aggregates;
            drop function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb);
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ insert into {schema}.levee_audit (id, at, scope, subject, operation, input)
                    values (p_id, now(), p_scope, p_subject, p_operation, p_input) $$;
            {LeveeSchema.Grants("history_upgrade_app", schema)}
            """);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "history_upgrade_app", Password = "audit" }.ConnectionString;
        var principal = new SystemPrincipal("upgrade-history");

        async Task<Result<Unit>> SendAsync()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddDbContext<UpgradingAuditDb>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<UpgradingAuditDb>();
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            using var host = builder.Build();
            return await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EmitPlatformReview(), principal, Ct);
        }

        // A write of no aggregate audits through the five-argument writer, which an installation not yet upgraded has.
        var before = await SendAsync();
        await postgres.ExecuteAsync(LeveeSchema.Upgrade(schema) + LeveeSchema.Upgrade(schema) + LeveeSchema.Grants("history_upgrade_app", schema));
        var after = await SendAsync();

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.True(after.IsSuccess, after.Error?.Message);
        Assert.Equal(2, await postgres.CountAsync($"select count(*) from {schema}.levee_audit where subject = $1 and aggregates = '[]'", principal.Subject));
        Assert.Equal("True", await postgres.TextAsync(
            $"select has_function_privilege('history_upgrade_app', '{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb)', 'execute')"));
    }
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
/// Notes whose callbacks track roots inside the unit of work's save: one added as the save begins, which it writes, and one
/// added and let go once it's written, which it never does.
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
                Add(phantom);
                Entry(phantom).State = EntityState.Detached;
            }
        };
    }

    public Note? Companion { get; set; }

    public Note? Phantom { get; set; }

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
public sealed record NoteWithCallbacks(string Tenant, Guid Note, Guid Companion, Guid Phantom) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface ICallbackNotes : IRepository<Note>
{
    /// <summary>Adds <paramref name="note"/>, and has the context's callbacks track the other two as it's saved.</summary>
    void Add(Note note, Note companion, Note phantom);
}

[Adapter]
internal sealed class EfCallbackNotes(CallbackNotesDb db) : ICallbackNotes
{
    public void Add(Note note, Note companion, Note phantom)
    {
        db.Add(note);
        db.Companion = companion;
        db.Phantom = phantom;
    }
}

internal sealed class NoteWithCallbacksHandler(ICallbackNotes notes) : IOperationHandler<NoteWithCallbacks, Unit>
{
    public Task<Result<Unit>> HandleAsync(NoteWithCallbacks operation, OperationContext context, CancellationToken ct)
    {
        var text = NoteText.From("callback").Value;
        notes.Add(Note.Create(operation.Note, operation.Tenant, text, context.Now), Note.Create(operation.Companion, operation.Tenant, text, context.Now),
            Note.Create(operation.Phantom, operation.Tenant, text, context.Now));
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

    public void Relabel(string label) => Label = label;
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
