using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed class AggregateHistoryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build<TContext>()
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
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private async Task ShelvesAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'shelves'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table shelves (id uuid primary key, tenant text not null, label text not null);
                {LeveeSchema.Isolation("shelves", "tenant")}
                """);
        }
    }

    [Fact]
    public async Task A_notes_history_names_who_changed_it_and_through_which_operation_oldest_first()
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
        Assert.True(history.Value[0].At <= history.Value[1].At);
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
    public async Task A_typed_id_reads_the_history_of_its_root_created_changed_and_removed()
    {
        await ShelvesAsync();
        using var host = Build<ShelvesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var shelf = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new PutShelf(tenant, shelf, "a"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutShelf(tenant, other, "b"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LabelShelf(tenant, shelf, "c"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new RemoveShelf(tenant, shelf), ada, Ct)).IsSuccess);

        var history = await dispatcher.SendAsync(new ShelfHistory(tenant, shelf), ada, Ct);

        Assert.True(history.IsSuccess, history.Error?.Message);
        Assert.Equal(["probe.shelf_put", "probe.shelf_label", "probe.shelf_remove"], history.Value);
        // As stored: the typed id's own value, under its root's table.
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where aggregates @> $1::jsonb and operation = 'probe.shelf_label'",
            $$"""[{"root":"shelves","id":"{{shelf}}"}]"""));
    }

    [Fact]
    public async Task One_write_of_two_aggregates_records_both()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'yards'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table yards (id uuid primary key, tenant text not null);
                create table pallets (id uuid primary key, tenant text not null, yard_id uuid not null references yards (id));
                {LeveeSchema.Isolation("yards", "tenant")}
                {LeveeSchema.Isolation("pallets", "tenant")}
                """);
        }
        using var host = Build<YardsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (yard, pallet) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.True((await dispatcher.SendAsync(new OpenYard(tenant, yard, pallet), ada, Ct)).IsSuccess);

        Assert.Equal(2, await postgres.CountAsync(
            "select jsonb_array_length(aggregates)::bigint from levee_audit where scope = $1 and operation = 'probe.yard_open'", tenant));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and aggregates @> $2::jsonb and aggregates @> $3::jsonb",
            tenant, $$"""[{"root":"yards","id":"{{yard}}"}]""", $$"""[{"root":"pallets","id":"{{pallet}}"}]"""));
    }

    [Fact]
    public async Task An_id_that_keys_two_roots_is_refused_with_the_fix()
    {
        using var host = Build<YardsDb>();
        await using var scope = host.Services.CreateAsyncScope();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAggregateHistory>().OfAsync(Guid.CreateVersion7(), Ct));

        Assert.StartsWith("A Guid keys Pallet and Yard in YardsDb, so whose history to read can't be told. Fix: key each root by an id of its own type",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_id_that_keys_no_root_is_refused_with_the_fix()
    {
        using var host = Build<SampleDbContext>();
        await using var scope = host.Services.CreateAsyncScope();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAggregateHistory>().OfAsync(new ShelfId(Guid.CreateVersion7()), Ct));

        Assert.StartsWith("No aggregate root in SampleDbContext is keyed by a ShelfId, so there's no history to read by one. Fix: name the root by the type of its key",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installation_from_before_alpha5_keeps_its_audit_through_the_upgrade_and_records_aggregates_after()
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

        async Task WriteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var command = new NpgsqlCommand($"select set_config('levee.scope', 'acme', true); {sql}", connection, tx);
            await command.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }

        await WriteAsync($"select {schema}.levee_audit_write(gen_random_uuid(), 'acme', 'ada', 'notes.create', '{{}}')");
        await postgres.ExecuteAsync(LeveeSchema.Upgrade(schema) + LeveeSchema.Upgrade(schema));
        await WriteAsync($"select {schema}.levee_audit_write(gen_random_uuid(), 'acme', 'ada', 'notes.edit', '{{}}')");
        await WriteAsync($$"""select {{schema}}.levee_audit_write(gen_random_uuid(), 'acme', 'ada', 'notes.edit', '{}', '[{"root":"notes","id":"1"}]')""");

        Assert.Equal(2, await postgres.CountAsync($"select count(*) from {schema}.levee_audit where aggregates = '[]'"));
        Assert.Equal(1, await postgres.CountAsync($$"""select count(*) from {{schema}}.levee_audit where aggregates @> '[{"root":"notes","id":"1"}]'"""));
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
