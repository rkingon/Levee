using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool work = false, string? bannedWords = "list", bool seal = false, ILoggerProvider? logs = null, string? translations = null,
        Action<IServiceCollection>? more = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = bannedWords;
        builder.Configuration["Sample:Translations"] = translations;
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddDataProtection();
        services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs(sealSecrets: seal)
            .AddWorker<Ping, PingWorker>()
            .AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        services.AddScoped<IJobPrincipals, RestoreMembers>();
        more?.Invoke(services);
        return builder.Build();
    }

    private IHost BuildOnPool(NpgsqlDataSource pool, IJobPrincipals? restored = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(pool);
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(pool));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
        {
            if (restored is not null)
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            }
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (restored is not null)
        {
            builder.Services.AddSingleton(restored);
        }
        return builder.Build();
    }

    [Fact]
    public async Task A_note_is_held_to_its_text_however_its_text_is_set()
    {
        using var host = Build(bannedWords: "list");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "fine"), ada, Ct)).Value;

        var edited = await dispatcher.SendAsync(new EditNote(note.Id, acme, "spam", note.Version), ada, Ct);

        Assert.Equal("note.banned", edited.Error!.Code);
    }

    [Fact]
    public async Task An_unscoped_operation_sees_no_tenants_rows_and_a_platform_one_sees_them_all()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "mine"), ada, Ct)).IsSuccess);

        var none = await dispatcher.SendAsync(new CountUnscoped(), new SystemPrincipal("anyone"), Ct);
        var all = await dispatcher.SendAsync(new CountPlatform(), new SystemPrincipal("operator"), Ct);

        Assert.Equal(0, none.Value);
        Assert.True(all.Value >= 1);
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_write_commits_with_its_audit_and_reads_see_only_their_scope()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();

        var created = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, " milk "), ada, Ct);
        var mine = await dispatcher.SendAsync(new ListNotes(acme), ada, Ct);
        var theirs = await dispatcher.SendAsync(new ListNotes(globex), bob, Ct);

        Assert.Equal("milk", created.Value.Text);
        Assert.Equal([created.Value.Id], mine.Value.Select(n => n.Id));
        Assert.Empty(theirs.Value);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create'", acme));
    }

    [Fact]
    public async Task A_denied_caller_changes_nothing()
    {
        using var host = Build();
        var (acme, _) = NewTenant();
        var (_, bob) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "milk"), bob, Ct);

        Assert.Equal("access.tenant", result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1", acme));
    }

    [Fact]
    public async Task A_read_that_writes_fails_at_the_database()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new Sneak(acme), ada, Ct);

        Assert.Equal(LeveeErrors.UndeclaredWrite, result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
    }

    [Fact]
    public async Task A_write_outside_its_scope_fails_at_the_database()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, _) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new Trespass(acme, globex), ada, Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
    }

    [Fact]
    public async Task The_audit_is_append_only_even_to_its_owner()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "milk"), ada, Ct);

        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync($"delete from levee_audit where scope = '{acme}'"));
    }

    [Fact]
    public async Task A_repeated_create_conflicts_instead_of_writing_twice()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var create = new CreateNote(Guid.CreateVersion7(), acme, "milk");

        await dispatcher.SendAsync(create, ada, Ct);
        var again = await dispatcher.SendAsync(create, ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Conflict), (again.Error!.Kind, again.Error.Code));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
    }

    [Theory]
    [InlineData("40001", LeveeErrors.Contention)]
    [InlineData("40P01", LeveeErrors.Contention)]
    [InlineData("57P03", LeveeErrors.StoreUnavailable)]
    // The server stopped it (an operator's cancel or a statement timeout, a shutdown), at a statement or at COMMIT.
    [InlineData("57014", LeveeErrors.StoreUnavailable)]
    [InlineData("57P01", LeveeErrors.StoreUnavailable)]
    [InlineData("57P02", LeveeErrors.StoreUnavailable)]
    public async Task Contention_and_an_unready_store_are_unavailable_so_callers_and_jobs_retry(string sqlState, string code)
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        var failed = new DbUpdateException("save failed", new PostgresException("no", "ERROR", "ERROR", sqlState));

        Assert.Equal((ErrorKind.Unavailable, code, true), store.Classify(failed) is { } e ? (e.Kind, e.Code, e.Transient) : default);
    }

    [Theory]
    [InlineData("23514")]
    [InlineData("23503")]
    [InlineData("23502")]
    [InlineData("P0001")]
    public async Task A_rule_the_store_holds_is_a_conflict_no_retry_can_fix(string sqlState)
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        var refused = store.Classify(new DbUpdateException("commit failed", new PostgresException("no", "ERROR", "ERROR", sqlState)));

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ConstraintViolation, false), (refused!.Kind, refused.Code, refused.Transient));
    }

    /// <summary>
    /// A write a row's policy refused is told for the level it wrote at, by the store that knows why: at a parent's, how a
    /// member writes there and how the app opens a table to it; at a partition's, outside its scope alone.
    /// </summary>
    [Fact]
    public async Task A_row_policys_refusal_is_told_for_the_level_the_write_was_at()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        var refused = new DbUpdateException("save failed", new PostgresException("new row violates row-level security policy", "ERROR", "ERROR",
            PostgresErrorCodes.InsufficientPrivilege, routine: "ExecWithCheckOptions"));

        var parent = store.Classify(refused, ScopeLevel.Parent);
        var partition = store.Classify(refused, ScopeLevel.Partition);

        Assert.Equal((LeveeErrors.ScopeViolation, LeveeErrors.ScopeViolation), (parent?.Code, partition?.Code));
        Assert.Contains("migrationBuilder.EnableScopeParentWrites(\"<your_table>\", \"<your_parent_column>\")", parent!.Message, StringComparison.Ordinal);
        Assert.Equal("It tried to write outside its scope.", partition!.Message);
    }

    [Fact]
    public async Task Levees_schema_lives_where_the_app_keeps_its_tables()
    {
        await postgres.ExecuteAsync("create schema elsewhere; create table elsewhere.things (id int primary key, tenant text not null);");
        await postgres.ExecuteAsync(LeveeSchema.Create("elsewhere") + LeveeSchema.Isolation("elsewhere.things", "tenant", schema: "elsewhere"));

        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = 'elsewhere' and p.proname = 'levee_scope'"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_tables where schemaname = 'elsewhere' and tablename = 'levee_audit'"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_policies where schemaname = 'elsewhere' and tablename = 'things'"));
    }

    [Fact]
    public async Task An_unreachable_store_is_unavailable()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        Assert.Equal(LeveeErrors.StoreUnavailable, store.Classify(new NpgsqlException("down", new TimeoutException()))?.Code);
        Assert.Null(store.Classify(new InvalidOperationException("a bug")));
        // The caller's own cancel, which Npgsql carries the server's 57014 inside: the dispatcher's to answer, not the store's.
        Assert.Null(store.Classify(new OperationCanceledException("cancelled", new PostgresException("canceling statement", "ERROR", "ERROR", "57014"))));
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), store.Classify(new DbUpdateConcurrencyException("0 rows")) is { } stale ? (stale.Kind, stale.Code) : default);
        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidValue),
            store.Classify(new PostgresException("invalid input syntax for type uuid", "ERROR", "ERROR", PostgresErrorCodes.InvalidTextRepresentation)) is { } value ? (value.Kind, value.Code) : default);
    }

    [Fact]
    public async Task An_adapter_flushes_to_read_its_own_writes_and_only_the_dispatcher_commits()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new FlushThenRead(acme), ada, Ct);
        using var outside = host.Services.CreateScope();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => outside.ServiceProvider.GetRequiredService<IFlush>().FlushAsync(Ct));

        Assert.Equal(1, read.Value);
        Assert.Contains("outside an operation", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_client_reads_the_contract_from_Contracts_alone()
    {
        var create = Sample.Contracts.LeveeCatalog.Catalog.Find(typeof(CreateNote))!;

        Assert.Equal(("notes.create", Idempotency.Conflicts), (create.Name, create.Idempotency));
        Assert.Equal(["note.empty", "note.banned"], create.Errors);
    }

    [Fact]
    public async Task The_app_role_writes_the_audit_only_through_Levee()
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var forge = new NpgsqlCommand(
            "insert into levee_audit (id, at, scope, subject, operation, input) values (gen_random_uuid(), now(), null, 'someone-else', 'x', '{}')", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => forge.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task The_apps_context_runs_nothing_outside_an_operation()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        var (tenant, _) = NewTenant();
        var now = TimeProvider.System.GetUtcNow();

        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        // Two rows: EF wraps them in a transaction of its own, which isn't an operation's.
        db.Set<Note>().AddRange(Note.Create(Guid.CreateVersion7(now), tenant, Sample.Domain.NoteText.From("one").Value, now), Note.Create(Guid.CreateVersion7(now), tenant, Sample.Domain.NoteText.From("two").Value, now));
        var saved = await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(Ct));
        db.ChangeTracker.Clear();

        Assert.Contains("outside an operation's unit of work", raw.Message, StringComparison.Ordinal);
        Assert.Contains("outside an operation's unit of work", saved.ToString(), StringComparison.Ordinal);
        using (LeveeOwner.Run())
        {
            using (LeveeOwner.Run())
            {
            }
            // The guard steps aside for owner work, an inner Run's end included; the role and row-level security still hold it.
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        Assert.True(await db.Database.CanConnectAsync(Ct));
    }

    [Fact]
    public async Task A_transaction_an_operation_finished_lets_nothing_through_after_it()
    {
        // One pooled connection: Npgsql hands a connection's transaction object to its next transaction, so the operation's vouches for nothing after it.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.App) { MaxPoolSize = 1 }.ConnectionString));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // Oxbow's tables are in the fixture's database: without it, the isolation check rightly finds them unprotected.
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var (tenant, ada) = NewTenant();
        var now = TimeProvider.System.GetUtcNow();
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(now), tenant, "inside"), ada, Ct)).IsSuccess);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        await using var own = await db.Database.BeginTransactionAsync(Ct);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));

        Assert.Contains("outside an operation's unit of work", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Postgres_own_refusals_are_classified_as_they_happen()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("create table plans (id uuid primary key, tenant text not null); "
                + LeveeSchema.Shared("plans") + " insert into plans values ('00000000-0000-0000-0000-000000000001', 'any');", owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<PlansDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PlansDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        async Task<Error?> Refused(Func<PlansDb, IFlush, Task> work)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var factory = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
            await using var unit = await factory.BeginAsync(new WorkScope("acme", ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            try
            {
                await work(scope.ServiceProvider.GetRequiredService<PlansDb>(), scope.ServiceProvider.GetRequiredService<IFlush>());
                return null;
            }
            catch (Exception e)
            {
                return factory.Classify(e);
            }
        }

        // A scope's write to a shared row: row-level security hides it from the update, so no row changes.
        var stale = await Refused(async (db, flush) =>
        {
            db.Update(new Ledger(Guid.Parse("00000000-0000-0000-0000-000000000001"), "mine"));
            await flush.FlushAsync(Ct);
        });
        var value = await Refused((db, _) => db.Database.ExecuteSqlRawAsync("select 'not-a-uuid'::uuid", Ct));
        var bug = await Refused((db, _) => db.Database.ExecuteSqlRawAsync("select 1/0", Ct));

        Assert.Equal(LeveeErrors.Stale, stale?.Code);
        Assert.Equal(LeveeErrors.InvalidValue, value?.Code);
        Assert.Null(bug);
    }

    private sealed class PlansDb(DbContextOptions<PlansDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("plans");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    [Fact]
    public async Task Owner_work_lasts_until_its_last_run_ends_in_any_order()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();

        var outer = LeveeOwner.Run();
        var inner = LeveeOwner.Run();
        outer.Dispose();
        Assert.Equal(0, await db.Database.ExecuteSqlRawAsync("delete from notes where false", Ct));
        inner.Dispose();
        inner.Dispose();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes where false", Ct));
    }

    [Fact]
    public async Task The_audit_is_stamped_by_the_database_not_its_caller()
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var backdate = new NpgsqlCommand(
            "select levee_audit_write(gen_random_uuid(), '2001-01-01'::timestamptz, null, 'someone', 'x', '{}')", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => backdate.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.UndefinedFunction, refused.SqlState);
    }

    [Fact]
    public async Task An_unscoped_write_commits_its_audit_with_an_ordinary_function_owner()
    {
        await postgres.ExecuteAsync("create role review_audit_owner; grant usage on schema public to review_audit_owner;" +
            "alter table public.levee_audit owner to review_audit_owner; alter table public.levee_audit_aggregate owner to review_audit_owner; alter table public.levee_audit_part owner to review_audit_owner;" +
            "alter function public.levee_audit_write(uuid,text,text,text,jsonb) owner to review_audit_owner;" +
            "alter function public.levee_audit_write(uuid,text,text,text,jsonb,jsonb) owner to review_audit_owner;");
        try
        {
            await using var pool = NpgsqlDataSource.Create(postgres.App);
            using var host = BuildOnPool(pool);
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            var identity = new SystemPrincipal("review-writer");
            var control = await dispatcher.SendAsync(new EmitPlatformReview(), identity, Ct);
            Assert.True(control.IsSuccess, control.Error?.Message);
            var written = await dispatcher.SendAsync(new EmitUnscopedReview(), identity, Ct);
            Assert.True(written.IsSuccess, written.Error?.Code + " " + written.Error?.Message);
        }
        finally
        {
            await postgres.ExecuteAsync("alter table public.levee_audit owner to current_user; alter table public.levee_audit_aggregate owner to current_user; alter table public.levee_audit_part owner to current_user; " +
                "alter function public.levee_audit_write(uuid,text,text,text,jsonb) owner to current_user;" +
                "alter function public.levee_audit_write(uuid,text,text,text,jsonb,jsonb) owner to current_user;");
        }
    }
}
