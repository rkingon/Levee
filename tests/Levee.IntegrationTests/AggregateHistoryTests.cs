using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed class AggregateHistoryTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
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
            set search_path = alternate, public;
            {PostgresFixture.SampleHeld}
            reset search_path;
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
    public async Task With_EFs_savepoints_off_an_update_of_a_row_raw_SQL_inserted_in_the_same_transaction_is_named()
    {
        await TableAsync("tallies", "id uuid primary key, tenant text not null, label text not null");
        using var host = Build<SavepointTalliesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var tally = Guid.CreateVersion7();

        Assert.True((await dispatcher.SendAsync(new InsertThenRelabelTally(tenant, tally), ada, Ct)).IsSuccess);

        // The save is a subtransaction of Levee's own, so the update moves the row's version past the insert's.
        Assert.Equal("tracked", await postgres.TextAsync("select label from tallies where id = $1", tally));
        Assert.Equal(1, await NamingAsync("tallies", tally, "probe.tally_insert_relabel"));
    }

    [Fact]
    public async Task A_flush_a_change_detection_callback_runs_fails_the_operation()
    {
        await TableAsync("tallies", "id uuid primary key, tenant text not null, label text not null");
        using var host = Build<SavepointTalliesDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var tally = Guid.CreateVersion7();

        var written = await dispatcher.SendAsync(new InsertThenRelabelTally(tenant, tally, FlushAsItDetects: true), ada, Ct);

        Assert.Equal(ErrorKind.Internal, written.Error?.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from tallies where id = $1", tally));
    }

    [Fact]
    public async Task A_flush_refused_in_the_saves_own_bookkeeping_and_swallowed_fails_the_save_that_ran_it()
    {
        await TableAsync("tallies", "id uuid primary key, tenant text not null, label text not null");
        using var host = Build<LateFlushTalliesDb>();
        var (tenant, ada) = NewTenant();
        var tally = Guid.CreateVersion7();

        var written = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new LateFlushTally(tenant, tally), ada, Ct);

        // The handler's own flush is refused, so nothing after it runs on a save whose bookkeeping failed.
        Assert.Equal(ErrorKind.Internal, written.Error?.Kind);
        Assert.False(LateFlushTallyHandler.FlushAnswered.ContainsKey(tally));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from tallies where id = $1", tally));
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
        // With the scope functions production's owner owns beside its writers, which only their owner and those granted them may run.
        await postgres.ExecuteAsync("create role audit_definer nosuperuser nobypassrls; grant usage on schema public to audit_definer; "
            + "grant execute on function public.levee_scope(), public.levee_platform() to audit_definer;");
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
        await using (var install = owner.CreateCommand(AuditUpgradeTests.Previous))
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
