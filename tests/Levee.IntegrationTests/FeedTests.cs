using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class Dispatch
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Body { get; set; }

    public bool Ready { get; set; }
}

internal sealed class DispatchTag
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public Guid DispatchId { get; init; }
}

internal readonly record struct NoteId(Guid Value);

/// <summary>A feed keyed by a typed id, stored as the uuid it converts to.</summary>
internal sealed class DispatchNote
{
    public NoteId Id { get; init; }

    public required string Tenant { get; init; }
}

/// <summary>A feed keyed by a column the entity has no member for.</summary>
internal sealed class DispatchShadow
{
    public required string Tenant { get; init; }
}

/// <summary>Dispatches, and a table beside them that isn't a feed.</summary>
internal abstract class DispatchesModel(DbContextOptions options, bool feed) : DbContext(options)
{

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Dispatch>(e =>
        {
            e.ToTable("dispatches");
            e.HasKey(d => d.Id);
            if (feed)
            {
                e.HasFeed();
            }
        });
        modelBuilder.Entity<DispatchTag>(e => e.ToTable("dispatch_tags"));
        modelBuilder.Entity<DispatchShadow>(e =>
        {
            e.ToTable("dispatch_shadows");
            e.Property<Guid>("Id");
            e.HasKey("Id");
            if (feed)
            {
                e.HasFeed();
            }
        });
        modelBuilder.Entity<DispatchNote>(e =>
        {
            e.ToTable("dispatch_notes");
            e.Property(n => n.Id).HasConversion(id => id.Value, value => new NoteId(value));
            e.HasKey(n => n.Id);
            if (feed)
            {
                e.HasFeed();
            }
        });
    }
}

internal sealed class DispatchesDb(DbContextOptions<DispatchesDb> options) : DispatchesModel(options, feed: true);

/// <summary>The model before its feed: what a migration that adds one starts from.</summary>
internal sealed class DispatchesBeforeFeedDb(DbContextOptions<DispatchesBeforeFeedDb> options) : DispatchesModel(options, feed: false);

/// <summary>A feed as the app's own role reads it, through the unit of work, its table made by the migration EF writes from the model.</summary>
public sealed class FeedTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The SQL a migration from <paramref name="from"/>'s model to <paramref name="to"/>'s runs, as EF generates it.</summary>
    private static string Migration(DbContext? from, DbContext to)
    {
        var differ = to.GetService<IMigrationsModelDiffer>();
        var operations = differ.GetDifferences(from?.GetService<IDesignTimeModel>().Model.GetRelationalModel(), to.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        return string.Join("\n", to.GetService<IMigrationsSqlGenerator>().Generate(operations, to.GetService<IDesignTimeModel>().Model).Select(c => c.CommandText));
    }

    private DispatchesDb Model() => new(new DbContextOptionsBuilder<DispatchesDb>().UseNpgsql(postgres.Owner).Options);

    /// <summary>Once per database: the tables as their migration makes them, the feed's triggers after.</summary>
    private async Task TablesAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'dispatches'") == 0)
        {
            await using var db = Model();
            await postgres.ExecuteAsync($"""
                {Migration(null, db)}
                {LeveeSchema.Isolation("dispatches", "Tenant")}
                {LeveeSchema.Isolation("dispatch_tags", "Tenant")}
                {LeveeSchema.Isolation("dispatch_notes", "Tenant")}
                {LeveeSchema.Isolation("dispatch_shadows", "Tenant")}
                {LeveeSchema.Feed("dispatches", "Id")}
                {LeveeSchema.Feed("dispatch_notes", "Id")}
                {LeveeSchema.Feed("dispatch_shadows", "Id")}
                """);
        }
    }

    private async Task<NpgsqlConnection> AsAppAsync(string tenant)
    {
        var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await RunAsync(app, "begin");
        await RunAsync(app, "select set_config('levee.scope', $1, true)", tenant);
        return app;
    }

    private static async Task<object?> RunAsync(NpgsqlConnection connection, string sql, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var p in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = p });
        }
        return await command.ExecuteScalarAsync(Ct);
    }

    private static Task<object?> InsertAsync(NpgsqlConnection connection, string tenant, Guid id, string body, bool ready = true) =>
        RunAsync(connection, "insert into dispatches (\"Id\", \"Tenant\", \"Body\", \"Ready\") values ($1, $2, $3, $4)", id, tenant, body, ready);

    private IHost Host(Action<DbContextOptionsBuilder>? options = null, Action<Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.NpgsqlDbContextOptionsBuilder>? npgsql = null,
        bool operations = false)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<DispatchesDb>(o =>
        {
            o.UseNpgsql(postgres.App, n => npgsql?.Invoke(n));
            options?.Invoke(o);
        });
        if (operations)
        {
            builder.Configuration["Sample:BannedWords"] = "list";
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddScoped<IAdmission, PagesDispatchesAsItAdmits>();
        }
        builder.Services.AddLeveePostgres<DispatchesDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    /// <summary>A page read as the app's role, in an operation's read-only transaction in <paramref name="tenant"/>'s scope.</summary>
    private static async Task<FeedPage<Dispatch>> PageAsync(IHost host, string tenant, FeedCursor cursor, int take,
        Func<IQueryable<Dispatch>, IQueryable<Dispatch>>? filter = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var dispatches = scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<Dispatch>();
        return await (filter ?? (q => q)).Invoke(dispatches).AfterAsync(cursor, take, Ct);
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    [Fact]
    public async Task A_row_whose_transaction_commits_after_a_later_one_is_read_once_it_has_never_skipped()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (early, late) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // The early row's transaction begins first and commits last: a cursor by key or by time would pass it before it's there.
        await using var first = await AsAppAsync(tenant);
        await InsertAsync(first, tenant, early, "early");
        await using (var second = await AsAppAsync(tenant))
        {
            await InsertAsync(second, tenant, late, "late");
            await RunAsync(second, "commit");
        }
        var held = await PageAsync(host, tenant, FeedCursor.Start, 10);
        await RunAsync(first, "commit");
        var after = await PageAsync(host, tenant, held.Next, 10);

        Assert.Empty(held.Rows);
        Assert.Equal(FeedCursor.Start, held.Next);
        Assert.Equal([early, late], after.Rows.Select(d => d.Id));
        Assert.Empty((await PageAsync(host, tenant, after.Next, 10)).Rows);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_page_says_a_committed_row_is_held_back_behind_an_older_transaction_still_running_and_only_one_its_query_keeps()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (old, early, late) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, old, "old");
            await RunAsync(writer, "commit");
        }

        await using var first = await AsAppAsync(tenant);
        await InsertAsync(first, tenant, early, "early");
        await using (var second = await AsAppAsync(tenant))
        {
            await InsertAsync(second, tenant, late, "late", ready: false);
            await RunAsync(second, "commit");
        }
        var held = await PageAsync(host, tenant, FeedCursor.Start, 10);
        var heldReady = await PageAsync(host, tenant, FeedCursor.Start, 10, q => q.Where(d => d.Ready));
        var heldPast = await PageAsync(host, tenant, held.Next, 10);
        await RunAsync(first, "commit");
        var after = await PageAsync(host, tenant, held.Next, 10);

        Assert.Equal("old pending", Said(held));
        Assert.Equal("old", Said(heldReady));
        Assert.Equal(" pending", Said(heldPast));
        Assert.Equal("early,late", Said(after));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// What's waiting is read in the page's own statement: in read committed (a write's), with the context's null semantics
    /// the database's own, an empty page and a full one each answer in one command.
    /// </summary>
    [Fact]
    public async Task A_page_and_what_it_says_is_waiting_are_one_statement_in_read_committed_under_relational_nulls()
    {
        await TablesAsync();
        var commands = new Commands();
        using var host = Host(o => o.AddInterceptors(commands), n => n.UseRelationalNulls());
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (old, early, late) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, old, "old");
            await RunAsync(writer, "commit");
        }
        await using var first = await AsAppAsync(tenant);
        await InsertAsync(first, tenant, early, "early");
        await using (var second = await AsAppAsync(tenant))
        {
            await InsertAsync(second, tenant, late, "late");
            await RunAsync(second, "commit");
        }

        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(tenant, ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var dispatches = scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<Dispatch>();
        var before = commands.Count;
        var full = await dispatches.AfterAsync(FeedCursor.Start, 10, Ct);
        var between = commands.Count;
        var empty = await dispatches.AfterAsync(full.Next, 10, Ct);

        Assert.Equal("old pending", Said(full));
        Assert.Equal(" pending", Said(empty));
        Assert.Equal((1, 1), (between - before, commands.Count - between));
        await RunAsync(first, "rollback");
        await host.StopAsync(Ct);
    }

    private sealed class Commands : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public override ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_feed_keyed_by_a_column_with_no_member_is_paged_by_it()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        await using (var writer = await AsAppAsync(tenant))
        {
            for (var i = 0; i < 3; i++)
            {
                await RunAsync(writer, "insert into dispatch_shadows (\"Id\", \"Tenant\") values (gen_random_uuid(), $1)", tenant);
            }
            await RunAsync(writer, "commit");
        }

        async Task<FeedPage<DispatchShadow>> PageAsync(FeedCursor cursor)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            return await scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<DispatchShadow>().AsNoTracking().AfterAsync(cursor, 2, Ct);
        }
        var first = await PageAsync(FeedCursor.Start);
        var second = await PageAsync(Wire(first.Next));

        Assert.Equal((2, 1), (first.Rows.Count, second.Rows.Count));
        Assert.Empty((await PageAsync(Wire(second.Next))).Rows);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// A page that says rows are held back is kept by no [Cached] read: the transaction holding them back rolls back, which moves
    /// no generation, and asking again reads them.
    /// </summary>
    [Fact]
    public async Task A_kept_read_whose_page_says_rows_are_held_back_keeps_nothing_and_reads_them_once_the_holder_rolls_back()
    {
        await TablesAsync();
        // Not started: the start holds the test assembly's whole catalog to a model of dispatches alone.
        using var host = Host(operations: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, other) = (NewTenant(), NewTenant());
        var (member, elsewhere) = (new Member("ada", tenant), new Member("ada", other));
        var (held, committed) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var holder = await AsAppAsync(tenant);
        await InsertAsync(holder, tenant, held, "held");
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, committed, "committed");
            await RunAsync(writer, "commit");
        }
        await using (var writer = await AsAppAsync(other))
        {
            await InsertAsync(writer, other, Guid.CreateVersion7(), "other");
            await RunAsync(writer, "commit");
        }

        var pending = await dispatcher.SendAsync(new KeptDispatches(tenant), member, Ct);
        await RunAsync(holder, "rollback");
        var after = await dispatcher.SendAsync(new KeptDispatches(tenant), member, Ct);
        var ready = await dispatcher.SendAsync(new KeptDispatches(other), elsewhere, Ct);
        var kept = await dispatcher.SendAsync(new KeptDispatches(other), elsewhere, Ct);

        Assert.Equal((0, true, 1), (pending.Value.Rows.Count, pending.Value.Pending, pending.Value.Run));
        Assert.Equal([committed], after.Value.Rows);
        Assert.Equal((false, 2), (after.Value.Pending, after.Value.Run));
        Assert.Equal((false, 1, 1), (ready.Value.Pending, ready.Value.Run, kept.Value.Run));
    }

    /// <summary>An admission's page is the call's too: one that says rows are held back answers nothing kept, and keeps nothing.</summary>
    [Fact]
    public async Task A_kept_read_whose_admission_sees_rows_held_back_isnt_answered_from_what_was_kept_nor_keeps()
    {
        await TablesAsync();
        // Not started, as above.
        using var host = Host(operations: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = NewTenant();
        var member = new Member("ada", tenant);
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, Guid.CreateVersion7(), "first");
            await RunAsync(writer, "commit");
        }

        var warmed = await dispatcher.SendAsync(new KeptDispatchesAdmitted(tenant), member, Ct);
        var kept = await dispatcher.SendAsync(new KeptDispatchesAdmitted(tenant), member, Ct);
        await using var holder = await AsAppAsync(tenant);
        await InsertAsync(holder, tenant, Guid.CreateVersion7(), "held");
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, Guid.CreateVersion7(), "committed");
            await RunAsync(writer, "commit");
        }
        var held = await dispatcher.SendAsync(new KeptDispatchesAdmitted(tenant), member, Ct);
        var again = await dispatcher.SendAsync(new KeptDispatchesAdmitted(tenant), member, Ct);
        await RunAsync(holder, "rollback");
        var after = await dispatcher.SendAsync(new KeptDispatchesAdmitted(tenant), member, Ct);

        // Neither held call kept what it read over the result kept before.
        Assert.Equal((1, 1, 2, 3, 1), (warmed.Value, kept.Value, held.Value, again.Value, after.Value));
    }

    /// <summary>A page as its rows' bodies, and whether it says rows are waiting.</summary>
    private static string Said(FeedPage<Dispatch> page) => string.Join(",", page.Rows.Select(d => d.Body)) + (page.Pending ? " pending" : "");

    /// <summary>A write reads its own inserts, which carry its transaction: none of them is committed, so none is waiting.</summary>
    [Fact]
    public async Task A_writer_reading_its_feed_before_it_rolls_back_isnt_told_its_own_rows_are_waiting()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        FeedPage<Dispatch> page;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            var db = scope.ServiceProvider.GetRequiredService<DispatchesDb>();
            db.Add(new Dispatch { Id = Guid.NewGuid(), Tenant = tenant, Body = "mine", Ready = true });
            await scope.ServiceProvider.GetRequiredService<IFlush>().FlushAsync(Ct);

            page = await db.Set<Dispatch>().AfterAsync(FeedCursor.Start, 10, Ct);
        }

        Assert.False(page.Pending);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from dispatches where \"Tenant\" = $1", tenant));
        await host.StopAsync(Ct);
    }

    /// <summary>The cursor at now, made in a read-only unit, its snapshot the unit's.</summary>
    private static async Task<FeedCursor> NowAsync(IHost host, string tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        return await scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<Dispatch>().NowAsync(Ct);
    }

    /// <summary>A cursor as a client keeps it: written to the wire and read back.</summary>
    private static FeedCursor Wire(FeedCursor cursor)
    {
        var read = System.Text.Json.JsonSerializer.Deserialize<FeedCursor>(System.Text.Json.JsonSerializer.Serialize(cursor, LeveeJson.Options), LeveeJson.Options);
        Assert.True(FeedCursor.TryParse(cursor.ToString(), out var parsed));
        Assert.Equal(cursor, read);
        Assert.Equal(cursor, parsed);
        return read;
    }

    [Theory]
    [InlineData(10)]
    [InlineData(1)]
    public async Task A_cursor_at_now_hands_what_commits_after_it_a_transaction_running_then_included_and_nothing_committed_before(int take)
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (before, running, committed, later) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, before, "before");
            await RunAsync(writer, "commit");
        }
        // Running begins first and commits after the cursor; committed begins after it and commits before the cursor.
        await using var open = await AsAppAsync(tenant);
        await InsertAsync(open, tenant, running, "running");
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, committed, "committed");
            await RunAsync(writer, "commit");
        }

        var now = Wire(await NowAsync(host, tenant));
        await RunAsync(open, "commit");
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, later, "later");
            await RunAsync(writer, "commit");
        }
        var read = new List<Guid>();
        var cursor = now;
        for (FeedPage<Dispatch> page; (page = await PageAsync(host, tenant, cursor, take)).Rows.Count > 0; cursor = Wire(page.Next))
        {
            read.AddRange(page.Rows.Select(d => d.Id));
        }

        Assert.Equal([running, later], read);
        Assert.Equal([before, running, committed, later], (await PageAsync(host, tenant, FeedCursor.Start, 10)).Rows.Select(d => d.Id));
        await host.StopAsync(Ct);
    }

    /// <summary>Now is the read's own snapshot, taken as its unit opened: a row committed since is after the cursor it makes.</summary>
    [Fact]
    public async Task A_cursor_at_now_made_in_a_read_is_at_the_snapshot_that_read_took_as_it_opened()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var since = Guid.CreateVersion7();
        FeedCursor now;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            await using (var writer = await AsAppAsync(tenant))
            {
                await InsertAsync(writer, tenant, since, "since");
                await RunAsync(writer, "commit");
            }
            now = await scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<Dispatch>().NowAsync(Ct);
        }

        Assert.Equal([since], (await PageAsync(host, tenant, Wire(now), 10)).Rows.Select(d => d.Id));
        await host.StopAsync(Ct);
    }

    /// <summary>A write's own inserts aren't committed as it asks for now: they're after the cursor, each handed once it commits.</summary>
    [Fact]
    public async Task A_cursor_at_now_a_writer_makes_hands_its_own_rows_once_it_commits_each_once_across_pages()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var mine = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).Order().ToList();
        FeedCursor now;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            var db = scope.ServiceProvider.GetRequiredService<DispatchesDb>();
            db.AddRange(mine.Select(id => new Dispatch { Id = id, Tenant = tenant, Body = "mine", Ready = true }));
            await scope.ServiceProvider.GetRequiredService<IFlush>().FlushAsync(Ct);
            // A later transaction committed first, so the writer's own is below the snapshot's end and named in the cursor.
            await using (var later = await AsAppAsync(tenant))
            {
                await InsertAsync(later, tenant, Guid.NewGuid(), "committed before now");
                await RunAsync(later, "commit");
            }
            now = Wire(await db.Set<Dispatch>().NowAsync(Ct));
            await unit.CommitAsync(Ct);
        }

        var read = new List<Guid>();
        var cursor = now;
        for (FeedPage<Dispatch> page; (page = await PageAsync(host, tenant, cursor, 1)).Rows.Count > 0; cursor = Wire(page.Next))
        {
            read.AddRange(page.Rows.Select(d => d.Id));
        }

        Assert.Equal(mine, read);
        await host.StopAsync(Ct);
    }

    [Fact]
    public void A_cursor_at_now_is_refused_on_a_standby_whose_snapshot_names_nothing_running()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Feeds.Now("true/740:742:/"));
        var primary = Feeds.Now("false/740:744:740,742/743");

        Assert.StartsWith("A feed's cursor at now was asked of a standby", refused.Message, StringComparison.Ordinal);
        Assert.Equal(new FeedCursor(740, null, 744, [740, 742, 743]), primary);
    }

    [Fact]
    public async Task A_cursor_at_now_on_a_quiet_feed_hands_only_what_comes_next()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (before, after) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, before, "before");
            await RunAsync(writer, "commit");
        }

        var now = Wire(await NowAsync(host, tenant));
        var empty = await PageAsync(host, tenant, now, 10);
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, after, "after");
            await RunAsync(writer, "commit");
        }

        Assert.Equal((0, false, now), (empty.Rows.Count, empty.Pending, empty.Next));
        Assert.Equal([after], (await PageAsync(host, tenant, empty.Next, 10)).Rows.Select(d => d.Id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Rows_one_transaction_wrote_are_paged_by_key_across_a_page_boundary_each_once()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        await using (var writer = await AsAppAsync(tenant))
        {
            foreach (var id in ids)
            {
                await InsertAsync(writer, tenant, id, "one of five");
            }
            await RunAsync(writer, "commit");
        }

        var read = new List<Guid>();
        var cursor = FeedCursor.Start;
        var pages = 0;
        for (FeedPage<Dispatch> page; (page = await PageAsync(host, tenant, cursor, 2)).Rows.Count > 0; cursor = page.Next, pages++)
        {
            read.AddRange(page.Rows.Select(d => d.Id));
        }

        Assert.Equal(3, pages);
        Assert.Equal(ids.Order(), read);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_feed_keyed_by_a_typed_id_is_paged_by_the_uuid_it_stores()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        await using (var writer = await AsAppAsync(tenant))
        {
            foreach (var id in ids)
            {
                await RunAsync(writer, "insert into dispatch_notes (\"Id\", \"Tenant\") values ($1, $2)", id, tenant);
            }
            await RunAsync(writer, "commit");
        }

        async Task<FeedPage<DispatchNote>> PageAsync(FeedCursor cursor)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            return await scope.ServiceProvider.GetRequiredService<DispatchesDb>().Set<DispatchNote>().AfterAsync(cursor, 2, Ct);
        }
        var first = await PageAsync(FeedCursor.Start);
        var second = await PageAsync(first.Next);

        Assert.Equal(ids.Order(), first.Rows.Concat(second.Rows).Select(n => n.Id.Value));
        Assert.Empty((await PageAsync(second.Next)).Rows);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task An_insert_carrying_an_older_transaction_is_given_its_own()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var id = Guid.NewGuid();
        await using var writer = await AsAppAsync(tenant);
        await RunAsync(writer, "insert into dispatches (\"Id\", \"Tenant\", \"Body\", \"Ready\", levee_txid) values ($1, $2, 'old', true, '3')", id, tenant);

        var own = await RunAsync(writer, "select levee_txid = pg_current_xact_id() from dispatches where \"Id\" = $1", id);
        await RunAsync(writer, "commit");

        Assert.Equal(true, own);
    }

    [Fact]
    public async Task An_update_of_a_rows_transaction_or_key_is_refused_and_of_anything_else_is_not()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var id = Guid.NewGuid();
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, id, "kept");
            await RunAsync(writer, "commit");
        }

        async Task<PostgresException?> UpdateAsync(string set)
        {
            await using var writer = await AsAppAsync(tenant);
            try
            {
                await RunAsync(writer, $"update dispatches set {set} where \"Id\" = $1", id);
                await RunAsync(writer, "commit");
                return null;
            }
            catch (PostgresException refused)
            {
                return refused;
            }
        }

        var moved = await UpdateAsync("levee_txid = pg_current_xact_id()");
        var rekeyed = await UpdateAsync("\"Id\" = gen_random_uuid()");
        var edited = await UpdateAsync("\"Body\" = 'edited', \"Id\" = \"Id\"");

        Assert.Equal(PostgresErrorCodes.RaiseException, moved?.SqlState);
        Assert.Contains("kept as inserted", moved!.MessageText, StringComparison.Ordinal);
        Assert.Equal(PostgresErrorCodes.RaiseException, rekeyed?.SqlState);
        Assert.Null(edited);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from dispatches where \"Id\" = $1 and \"Body\" = 'edited'", id));
    }

    [Fact]
    public async Task A_row_written_through_the_unit_of_work_is_given_its_transaction_and_read_in_the_feed()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var dispatch = new Dispatch { Id = Guid.NewGuid(), Tenant = tenant, Body = "through EF", Ready = true };
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            var db = scope.ServiceProvider.GetRequiredService<DispatchesDb>();
            db.Add(dispatch);
            await scope.ServiceProvider.GetRequiredService<IFlush>().FlushAsync(Ct);
            Assert.NotEqual(0UL, db.Entry(dispatch).Property<ulong>(Feeds.Column).CurrentValue);
            dispatch.Body = "edited through EF";
            await unit.CommitAsync(Ct);
        }

        var page = await PageAsync(host, tenant, FeedCursor.Start, 10);

        Assert.Equal("edited through EF", Assert.Single(page.Rows).Body);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_row_that_comes_to_match_the_filter_after_the_cursor_passed_it_isnt_read()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        var tenant = NewTenant();
        var (draft, sent) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, draft, "draft", ready: false);
            await RunAsync(writer, "commit");
        }
        await using (var writer = await AsAppAsync(tenant))
        {
            await InsertAsync(writer, tenant, sent, "sent");
            await RunAsync(writer, "commit");
        }
        static IQueryable<Dispatch> Ready(IQueryable<Dispatch> q) => q.Where(d => d.Ready);
        var first = await PageAsync(host, tenant, FeedCursor.Start, 10, Ready);
        await using (var writer = await AsAppAsync(tenant))
        {
            await RunAsync(writer, "update dispatches set \"Ready\" = true where \"Id\" = $1", draft);
            await RunAsync(writer, "commit");
        }

        var next = await PageAsync(host, tenant, first.Next, 10, Ready);

        // Covered is a row that matches from its insert on: the draft matched only after the cursor was past it.
        Assert.Equal([sent], first.Rows.Select(d => d.Id));
        Assert.Empty(next.Rows);
        Assert.Equal([draft, sent], (await PageAsync(host, tenant, FeedCursor.Start, 10, Ready)).Rows.Select(d => d.Id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_page_of_a_query_that_isnt_the_feeds_set_filtered_or_of_a_table_that_isnt_a_feed_is_refused()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(NewTenant(), ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var db = scope.ServiceProvider.GetRequiredService<DispatchesDb>();

        var joined = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Set<Dispatch>()
            .Join(db.Set<DispatchTag>(), d => d.Id, t => t.DispatchId, (d, _) => d).AfterAsync(FeedCursor.Start, 10, Ct));
        var many = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Set<DispatchTag>()
            .SelectMany(t => db.Set<Dispatch>().Where(d => d.Id == t.DispatchId)).AfterAsync(FeedCursor.Start, 10, Ct));
        var ordered = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Set<Dispatch>().OrderBy(d => d.Body).AfterAsync(FeedCursor.Start, 10, Ct));
        var notFeed = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Set<DispatchTag>().AfterAsync(FeedCursor.Start, 10, Ct));
        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Set<Dispatch>()
            .FromSqlRaw("select d.* from dispatches d join dispatch_tags t on t.\"DispatchId\" = d.\"Id\"").AfterAsync(FeedCursor.Start, 10, Ct));
        var filtered = await db.Set<Dispatch>().AsNoTracking().Where(d => d.Ready).Where(d => db.Set<DispatchTag>().Any(t => t.DispatchId == d.Id))
            .AfterAsync(FeedCursor.Start, 10, Ct);

        Assert.Contains("with Join on it", joined.Message, StringComparison.Ordinal);
        Assert.Contains("with SelectMany on it", many.Message, StringComparison.Ordinal);
        Assert.Contains("with OrderBy on it", ordered.Message, StringComparison.Ordinal);
        Assert.StartsWith("DispatchTag isn't a feed", notFeed.Message, StringComparison.Ordinal);
        Assert.Contains("with FromSqlQueryRootExpression on it", raw.Message, StringComparison.Ordinal);
        Assert.Empty(filtered.Rows);
    }

    [Fact]
    public async Task A_cursor_another_feed_handed_out_is_refused()
    {
        await TablesAsync();
        using var host = Host();
        await host.StartAsync(Ct);
        Assert.True(FeedCursor.TryParse(System.Buffers.Text.Base64Url.EncodeToString("12:not-a-uuid"u8), out var foreign));

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => PageAsync(host, NewTenant(), foreign, 10));

        Assert.StartsWith("The cursor isn't one of Dispatch's pages", refused.Message, StringComparison.Ordinal);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_migration_adding_a_feed_gives_the_rows_there_its_transaction_and_the_hosts_start_refuses_a_feed_without_its_triggers()
    {
        var app = await postgres.DatabaseAsync("feed_added");
        var owner = new NpgsqlConnectionStringBuilder(app) { Username = new NpgsqlConnectionStringBuilder(postgres.Owner).Username, Password = new NpgsqlConnectionStringBuilder(postgres.Owner).Password }.ConnectionString;
        await using var before = new DispatchesBeforeFeedDb(new DbContextOptionsBuilder<DispatchesBeforeFeedDb>().UseNpgsql(owner).Options);
        await using var after = new DispatchesDb(new DbContextOptionsBuilder<DispatchesDb>().UseNpgsql(owner).Options);
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var create = new NpgsqlCommand($"""
                {Migration(null, before)}
                {LeveeSchema.Isolation("dispatches", "Tenant")}
                {LeveeSchema.Isolation("dispatch_tags", "Tenant")}
                {LeveeSchema.Isolation("dispatch_notes", "Tenant")}
                {LeveeSchema.Isolation("dispatch_shadows", "Tenant")}
                set levee.platform = 'on';
                insert into dispatches ("Id", "Tenant", "Body", "Ready") values (gen_random_uuid(), 'a', 'before', true), (gen_random_uuid(), 'b', 'before', true);
                """, connection);
            await create.ExecuteNonQueryAsync(Ct);
            await using var added = new NpgsqlCommand($"""
                begin;
                {Migration(before, after)}
                select pg_current_xact_id()::text;
                """, connection);
            var migration = (string)(await added.ExecuteScalarAsync(Ct))!;
            await using var commit = new NpgsqlCommand("commit", connection);
            await commit.ExecuteNonQueryAsync(Ct);

            await using var given = new NpgsqlCommand("select count(*) from dispatches where levee_txid::text = $1", connection) { Parameters = { new() { Value = migration } } };
            Assert.Equal(2L, await given.ExecuteScalarAsync(Ct));
        }

        async Task StartAsync()
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Services.AddDbContext<DispatchesDb>(o => o.UseNpgsql(app));
            builder.Services.AddLeveePostgres<DispatchesDb>();
            using var host = builder.Build();
            await host.StartAsync(Ct);
            await host.StopAsync(Ct);
        }
        var unheld = await Assert.ThrowsAsync<InvalidOperationException>(StartAsync);
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var feed = new NpgsqlCommand(LeveeSchema.Feed("dispatches", "Id") + LeveeSchema.Feed("dispatch_notes", "Id") + LeveeSchema.Feed("dispatch_shadows", "Id"), connection);
            await feed.ExecuteNonQueryAsync(Ct);
        }
        await StartAsync();
        // A replica's trigger fires in no ordinary session.
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var replica = new NpgsqlCommand("alter table dispatches enable replica trigger levee_feed_insert; "
                + "alter table dispatch_notes enable replica trigger levee_feed_kept", connection);
            await replica.ExecuteNonQueryAsync(Ct);
        }
        var replicas = await Assert.ThrowsAsync<InvalidOperationException>(StartAsync);

        Assert.Contains("A feed's table isn't held as Levee holds it", unheld.Message, StringComparison.Ordinal);
        Assert.Contains("dispatches: no levee_feed_insert trigger", unheld.Message, StringComparison.Ordinal);
        Assert.Contains("dispatches: no levee_feed_kept trigger", unheld.Message, StringComparison.Ordinal);
        Assert.Contains("dispatches: no levee_feed_insert trigger", replicas.Message, StringComparison.Ordinal);
        Assert.Contains("dispatch_notes: no levee_feed_kept trigger", replicas.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("dispatches: no levee_feed_kept trigger", replicas.Message, StringComparison.Ordinal);
    }
}
