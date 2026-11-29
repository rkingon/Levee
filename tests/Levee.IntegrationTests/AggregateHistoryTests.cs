using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

    private IHost Build<TContext>(Action<IServiceCollection>? more = null, Func<IServiceProvider, IInterceptor>? interceptor = null)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<TContext>((sp, o) =>
        {
            o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
            if (interceptor is not null)
            {
                o.AddInterceptors(interceptor(sp));
            }
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        more?.Invoke(builder.Services);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    /// <summary>The audit records that name the aggregate in <paramref name="table"/> keyed by <paramref name="id"/>.</summary>
    private Task<long> NamingAsync(string table, object id, string? operation = null) => postgres.CountAsync(
        "select count(*) from levee_audit_aggregate g join levee_audit a on a.id = g.audit_id "
        + "where g.root_schema = 'public' and g.root_table = $1 and g.root_id = $2 and a.operation like $3", table, id.ToString()!, operation ?? "%");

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
        var (early, late) = (DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("2030-01-02T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        // Kept in the reverse of the order they're read in, so a read in the table's own order answers them backwards.
        foreach (var (id, at, operation) in new[] { (Guid.CreateVersion7(), late, "op.third"), (second, early, "op.second"), (first, early, "op.first") })
        {
            await postgres.ExecuteAsync($"""
                insert into levee_audit (id, at, scope, subject, operation, input) values ('{id}', '{at:O}', '{tenant}', '{ada.Subject}', '{operation}', '{"{}"}');
                insert into levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id) values ('{id}', '{tenant}', 'public', 'notes', '{note}');
                """);
        }

        var history = await dispatcher.SendAsync(new NoteHistory(note, tenant), ada, Ct);

        Assert.Equal([("op.first", early), ("op.second", early), ("op.third", late)], history.Value.Select(c => (c.Operation, c.At)));
    }

    [Fact]
    public async Task The_runtime_roles_read_of_one_aggregate_is_served_by_its_index()
    {
        var (tenant, ada) = NewTenant();
        await postgres.ExecuteAsync($"""
            insert into levee_audit (id, at, scope, subject, operation, input)
              select gen_random_uuid(), now(), '{tenant}', 'ada', 'notes.edit', '{"{}"}' from generate_series(1, 20000);
            insert into levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id)
              select id, scope, 'public', 'notes', gen_random_uuid()::text from levee_audit where scope = '{tenant}';
            analyze levee_audit; analyze levee_audit_aggregate;
            """);
        var sent = new SentCommands();
        using var host = Build<SampleDbContext>(interceptor: _ => sent);
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteHistory(Guid.CreateVersion7(), tenant), ada, Ct)).IsSuccess);
        var read = sent.Commands.Single(c => c.Text.Contains("levee_audit_aggregate", StringComparison.Ordinal));
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", connection, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var explain = new NpgsqlCommand("explain (format json) " + read.Text, connection, tx);
        foreach (var (name, value) in read.Parameters)
        {
            explain.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var plan = (string)(await explain.ExecuteScalarAsync(Ct))!;

        Assert.Contains("\"Index Name\": \"levee_audit_aggregate_root\"", plan, StringComparison.Ordinal);
        Assert.Matches("\"Index Cond\": \"\\(\\(?root_id = ", plan);
    }

    [Fact]
    public async Task The_runtime_role_reads_and_adds_to_its_own_scopes_aggregates_alone()
    {
        var (tenant, _) = NewTenant();
        var (elsewhere, _) = NewTenant();
        foreach (var scope in new[] { tenant, elsewhere })
        {
            var id = Guid.CreateVersion7();
            await postgres.ExecuteAsync($"""
                insert into levee_audit (id, at, scope, subject, operation, input) values ('{id}', now(), '{scope}', 'ada', 'notes.edit', '{"{}"}');
                insert into levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id) values ('{id}', '{scope}', 'public', 'notes', '1');
                """);
        }
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", connection, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var read = new NpgsqlCommand($"select string_agg(scope, ',') from levee_audit_aggregate where scope in ('{tenant}', '{elsewhere}')",
            connection, tx);

        Assert.Equal(tenant, (string?)await read.ExecuteScalarAsync(Ct));
        await using var add = new NpgsqlCommand("insert into levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id) "
            + $"values (gen_random_uuid(), '{tenant}', 'public', 'notes', '2')", connection, tx);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => add.ExecuteNonQueryAsync(Ct))).SqlState);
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
    public async Task A_table_is_the_relation_it_resolves_to_whatever_the_mapping_names()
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
    public async Task An_unqualified_table_the_search_path_resolves_elsewhere_is_that_table()
    {
        await postgres.ExecuteAsync($"""
            create schema if not exists alternate;
            grant usage on schema alternate to app;
            create table if not exists alternate.notes (id uuid primary key, tenant text not null, text text not null, created_at timestamptz not null);
            {LeveeSchema.Isolation("alternate.notes", "tenant")}
            """);
        var (tenant, ada) = NewTenant();
        var alternate = new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = "alternate,public" }.ConnectionString;
        Guid note;
        using (var elsewhere = BuildOn<SampleDbContext>(alternate))
        {
            note = (await elsewhere.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value.Id;
        }
        using var qualified = Build<QualifiedNotesDb>();

        var history = await qualified.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteHistory(note, tenant), ada, Ct);

        Assert.Empty(history.Value);
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_audit_aggregate where root_schema = 'alternate' and root_table = 'notes' and root_id = $1", note.ToString()));
    }

    private IHost BuildOn<TContext>(string connection)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(connection));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task A_typed_id_reads_the_history_of_its_root_created_changed_and_removed()
    {
        await TableAsync("shelves", "id uuid primary key, tenant text not null, label text not null, note text");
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
        Assert.Equal(1, await NamingAsync("shelves", shelf, "probe.shelf_label"));
    }

    [Fact]
    public async Task A_typed_id_over_an_integer_its_mapping_spells_INTEGER_keeps_history()
    {
        await TableAsync("counters", "id integer generated by default as identity primary key, tenant text not null, label text not null");
        using var host = Build<CountersDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var counter = (await dispatcher.SendAsync(new PutCounter(tenant, "a"), ada, Ct)).Value;
        Assert.True((await dispatcher.SendAsync(new LabelCounter(tenant, counter, "b"), ada, Ct)).IsSuccess);
        var history = await dispatcher.SendAsync(new CounterHistory(tenant, counter), ada, Ct);

        Assert.True(history.IsSuccess, history.Error?.Message);
        Assert.Equal(["probe.counter_put", "probe.counter_label"], history.Value);
    }

    [Fact]
    public async Task A_change_EF_sends_no_UPDATE_for_names_no_aggregate()
    {
        await TableAsync("shelves", "id uuid primary key, tenant text not null, label text not null, note text");
        using var host = Build<ShelvesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var shelf = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new PutShelf(tenant, shelf, "a"), ada, Ct)).IsSuccess);

        Assert.True((await dispatcher.SendAsync(new NoteShelf(tenant, shelf, "unsent"), ada, Ct)).IsSuccess);

        Assert.Equal(0, await NamingAsync("shelves", shelf, "probe.shelf_note"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.shelf_note'", tenant));
    }

    [Fact]
    public async Task A_context_that_detects_no_changes_writes_and_names_what_EF_would()
    {
        await TableAsync("tallies", "id uuid primary key, tenant text not null, label text not null");
        using var host = Build<ManualTalliesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var tally = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new PutTally(tenant, tally, "a"), ada, Ct)).IsSuccess);

        // Changed but never marked, in a context that leaves detecting to the app: EF writes nothing, so neither does Levee.
        Assert.True((await dispatcher.SendAsync(new LabelTally(tenant, tally, "b"), ada, Ct)).IsSuccess);

        Assert.Equal("a", await postgres.TextAsync("select label from tallies where id = $1", tally));
        Assert.Equal(0, await NamingAsync("tallies", tally, "probe.tally_label"));
        Assert.Equal(1, await NamingAsync("tallies", tally, "probe.tally_put"));
    }

    [Fact]
    public async Task A_flush_a_save_callback_runs_fails_the_operation()
    {
        using var host = Build<CallbackNotesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (note, companion) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var written = await dispatcher.SendAsync(new NoteWithCallbacks(tenant, note, companion, Phantom: null, FlushOnceWritten: true), ada, Ct);

        Assert.Equal(ErrorKind.Internal, written.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = any($1)", new[] { note, companion }));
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

        Assert.Equal(1, await NamingAsync("yards", yard, "probe.yard_open"));
        Assert.Equal(1, await NamingAsync("pallets", pallet, "probe.yard_open"));
    }

    [Fact]
    public async Task A_root_a_callback_adds_before_the_save_writes_is_written_and_named()
    {
        using var host = Build<CallbackNotesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (note, companion) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var written = await dispatcher.SendAsync(new NoteWithCallbacks(tenant, note, companion, Phantom: null), ada, Ct);

        Assert.True(written.IsSuccess, written.Error?.Message);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where id = $1", companion));
        Assert.Equal(1, await NamingAsync("notes", note));
        Assert.Equal(1, await NamingAsync("notes", companion));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_callback_that_tracks_or_moves_a_root_once_the_save_writes_fails_the_operation(bool track, bool remove)
    {
        using var host = Build<CallbackNotesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (note, companion, phantom) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        var written = await dispatcher.SendAsync(new NoteWithCallbacks(tenant, note, companion, track ? phantom : null, remove), ada, Ct);

        Assert.Equal(ErrorKind.Internal, written.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = any($1)", new[] { note, companion, phantom }));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1", tenant));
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
    public async Task A_caller_who_stops_waiting_once_the_audit_is_written_leaves_nothing_written()
    {
        var stop = new CancellationTokenSource();
        using var host = Build<SampleDbContext>(interceptor: _ => new StopAfterAudit(stop));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.SendAsync(new CreateNote(note, tenant, "first"), ada, stop.Token));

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

        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1", tenant));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit_aggregate where scope = $1", tenant));
        Assert.StartsWith("Label is keyed by a String stored as text, not a uuid or an integer, so its changes aren't named in the audit and its history isn't kept. "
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
        Assert.Equal("False", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_audit_aggregate', 'insert')"));
        Assert.Equal("True", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_audit_aggregate', 'select')"));
    }

    [Fact]
    public async Task An_ordinary_owners_writer_is_held_to_the_transactions_scope()
    {
        const string objects = "table public.levee_audit, table public.levee_audit_aggregate, table public.levee_audit_part, function public.levee_audit_write(uuid,text,text,text,jsonb), "
            + "function public.levee_audit_write(uuid,text,text,text,jsonb,jsonb), function public.levee_audit_write(uuid,text,text,text,jsonb,jsonb,jsonb)";
        await postgres.ExecuteAsync("create role audit_definer nosuperuser nobypassrls; grant usage on schema public to audit_definer;");
        await postgres.ExecuteAsync(string.Join(" ", objects.Split(", ").Select(o => $"alter {o} owner to audit_definer;")));
        try
        {
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var command = new NpgsqlCommand("""
                select set_config('levee.scope', 'acme', true);
                select levee_audit_write(gen_random_uuid(), 'globex', 'ada', 'notes.create', '{}', '[{"root_schema":"public","root_table":"notes","root_id":"1"}]');
                """, connection, tx);

            var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
            await tx.RollbackAsync(Ct);

            // In its own scope, the writer adds the record and its aggregate.
            var written = Guid.CreateVersion7();
            await using (var inScope = await connection.BeginTransactionAsync(Ct))
            await using (var write = new NpgsqlCommand($$"""
                select set_config('levee.scope', 'acme', true);
                select levee_audit_write('{{written}}', 'acme', 'ada', 'notes.create', '{}', '[{"root_schema":"public","root_table":"notes","root_id":"1"}]');
                """, connection, inScope))
            {
                await write.ExecuteNonQueryAsync(Ct);
                await inScope.CommitAsync(Ct);
            }
            Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit_aggregate where audit_id = $1", written));

            // The aggregates' own policy holds their owner too, whatever the record it names.
            await using var owner = new NpgsqlConnection(postgres.Owner);
            await owner.OpenAsync(Ct);
            await using var asOwner = await owner.BeginTransactionAsync(Ct);
            await using var stray = new NpgsqlCommand($"""
                select set_config('levee.scope', 'acme', true);
                set local role audit_definer;
                insert into levee_audit_aggregate (audit_id, scope, root_schema, root_table, root_id) values ('{written}', 'globex', 'public', 'notes', '2');
                """, owner, asOwner);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => stray.ExecuteNonQueryAsync(Ct))).SqlState);
        }
        finally
        {
            await postgres.ExecuteAsync(string.Join(" ", objects.Split(", ").Select(o => $"alter {o} owner to current_user;")));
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
            drop function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb, jsonb);
            drop function {schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb);
            drop table {schema}.levee_audit_part;
            drop table {schema}.levee_audit_aggregate;
            create or replace function {schema}.levee_audit_write(p_id uuid, p_scope text, p_subject text, p_operation text, p_input jsonb)
              returns void language sql security definer set search_path = {schema}, pg_temp
              as $$ insert into {schema}.levee_audit (id, at, scope, subject, operation, input)
                    values (p_id, now(), p_scope, p_subject, p_operation, p_input) $$;
            {LeveeSchema.Grants("history_upgrade_app", schema)}
            """);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "history_upgrade_app", Password = "audit" }.ConnectionString;
        var principal = new SystemPrincipal("upgrade-history");

        // A write of no aggregate audits through the five-argument writer, which an installation not yet upgraded has.
        var before = await SendAsync<UpgradingAuditDb>(app, new EmitPlatformReview(), principal);
        await postgres.ExecuteAsync(LeveeSchema.Upgrade(schema) + LeveeSchema.Upgrade(schema) + LeveeSchema.Grants("history_upgrade_app", schema));
        var after = await SendAsync<UpgradingAuditDb>(app, new EmitPlatformReview(), principal);

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.True(after.IsSuccess, after.Error?.Message);
        Assert.Equal(2, await postgres.CountAsync($"select count(*) from {schema}.levee_audit where subject = $1", principal.Subject));
        Assert.Equal("True", await postgres.TextAsync(
            $"select has_function_privilege('history_upgrade_app', '{schema}.levee_audit_write(uuid, text, text, text, jsonb, jsonb)', 'execute')"));
    }

    [Fact]
    public async Task An_installation_from_alpha1_audits_an_unscoped_write_once_upgraded()
    {
        await postgres.ExecuteAsync("create role legacy_owner login password 'audit'; create role legacy_app login password 'audit'; " +
            "create schema review_legacy authorization legacy_owner;");
        await using var owner = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.App) { Username = "legacy_owner", Password = "audit" }.ConnectionString);
        await using (var install = owner.CreateCommand(Alpha2UpgradeReviewTests.Previous))
        {
            await install.ExecuteNonQueryAsync(Ct);
        }
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "legacy_app", Password = "audit" }.ConnectionString;
        var principal = new SystemPrincipal("upgrade-alpha1");
        Assert.Equal(LeveeErrors.ScopeViolation, (await SendAsync<LegacyAuditDb>(app, new EmitUnscopedReview(), principal)).Error?.Code);

        await using (var upgrade = owner.CreateCommand(LeveeSchema.Upgrade("review_legacy") + LeveeSchema.Grants("legacy_app", "review_legacy")))
        {
            await upgrade.ExecuteNonQueryAsync(Ct);
        }
        var unscoped = await SendAsync<LegacyAuditDb>(app, new EmitUnscopedReview(), principal);

        Assert.True(unscoped.IsSuccess, unscoped.Error?.Message);
    }

    private static async Task<Result<Unit>> SendAsync<TContext>(string connection, IOperation<Unit> operation, Principal principal)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(connection));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        return await host.Services.GetRequiredService<Dispatcher>().SendAsync(operation, principal, Ct);
    }
}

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
