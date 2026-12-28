using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Levee.Testing's Postgres: the app's role held as production holds it.</summary>
public sealed class TestingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_hosts_log_reaches_the_test_with_what_threw()
    {
        List<string> lines = [];
        using (var logs = LoggerFactory.Create(l => l.AddProvider(new TestOutputLogs(lines.Add))))
        {
            logs.CreateLogger("Levee.Dispatcher").Log(LogLevel.Error, default, "notes.create failed unexpectedly", new InvalidOperationException("The clock is unset."), (said, _) => said);
        }

        Assert.StartsWith("fail: Levee.Dispatcher: notes.create failed unexpectedly\nSystem.InvalidOperationException: The clock is unset.", Assert.Single(lines),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_logged_after_its_test_ended_fails_none_of_the_hosts_work()
    {
        // As xunit refuses a write once its test has ended.
        using var logs = LoggerFactory.Create(l => l.AddProvider(new TestOutputLogs(_ => throw new InvalidOperationException("There is no currently active test."))));

        logs.CreateLogger("Levee.Dispatcher").Log(LogLevel.Error, default, "Late.", null, (said, _) => said);
    }

    [Fact]
    public async Task An_app_whose_migrations_add_Levees_schema_runs_them_alone()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            LeveeSchema = false,
            Migrate = async (owner, ct) =>
            {
                await using var connection = new NpgsqlConnection(owner);
                await connection.OpenAsync(ct);
                await using var create = new NpgsqlCommand(Levee.EntityFrameworkCore.LeveeSchema.Sql, connection);
                await create.ExecuteNonQueryAsync(ct);
            },
        }, Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var scope = new NpgsqlCommand("select levee_scope()", app);
        Assert.Equal("", await scope.ExecuteScalarAsync(Ct) as string ?? "");
    }

    [Fact]
    public async Task Levees_schema_may_be_its_own_as_in_production()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            LeveeSchema = false,
            Schema = "billing",
            Migrate = async (owner, ct) =>
            {
                await using var connection = new NpgsqlConnection(owner);
                await connection.OpenAsync(ct);
                await using var create = new NpgsqlCommand("create schema billing;" + Levee.EntityFrameworkCore.LeveeSchema.Create("billing"), connection);
                await create.ExecuteNonQueryAsync(ct);
            },
        }, Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var scope = new NpgsqlCommand("select billing.levee_scope()", app);
        Assert.Equal("", await scope.ExecuteScalarAsync(Ct) as string ?? "");
    }

    [Fact]
    public async Task The_app_role_is_held_to_row_level_security_and_writes_the_audit_only_through_Levee()
    {
        var migrated = false;
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Migrate = async (owner, ct) =>
            {
                migrated = true;
                await using var connection = new NpgsqlConnection(owner);
                await connection.OpenAsync(ct);
                await using var create = new NpgsqlCommand("create table notes (id uuid primary key, tenant text not null);", connection);
                await create.ExecuteNonQueryAsync(ct);
            },
            Sql = Levee.EntityFrameworkCore.LeveeSchema.Isolation("notes", "tenant") + "insert into notes values (gen_random_uuid(), 'acme');",
        }, Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from notes", app);
        await using var forge = new NpgsqlCommand("insert into levee_audit (id, at, scope, subject, operation, input) values (gen_random_uuid(), now(), null, 'x', 'x', '{}')", app);

        Assert.True(migrated);
        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => forge.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task A_fixture_that_names_no_image_runs_the_one_the_app_names_for_development_with_its_extension()
    {
        var options = new LeveePostgresOptions
        {
            Shared = true,
            Migrate = Installs("create extension vector; create table notes (id uuid primary key, tenant text not null, embedding vector(3));"),
        };

        await using var postgres = await LeveePostgres.StartAsync(options, Ct);

        Assert.Equal("pgvector/pgvector:pg17", options.Image);
        Assert.Equal(1d, await ScalarAsync<double>(postgres.App, "select '[1,2,3]'::vector <-> '[1,2,4]'::vector"));
    }

    [Fact]
    public async Task An_image_older_than_Levees_schema_is_refused_before_its_setup()
    {
        var migrated = false;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = "postgres:15-alpine",
            Migrate = (_, _) =>
            {
                migrated = true;
                return Task.CompletedTask;
            },
        }, Ct));

        Assert.False(migrated);
        Assert.Matches(@"^postgres:15-alpine runs Postgres 15\.\d+, and Levee's schema needs 16 or later\. Fix: name an image on Postgres 16 or later "
            + @"\(postgres:17-alpine; with pgvector, pgvector/pgvector:pg17\) where the fixture's comes from: its LeveePostgresOptions\.Image where it sets one, "
            + @"else the app's <LeveeDevPostgresImage>, which dotnet levee dev runs too\.$", refused.Message);
    }

    [Fact]
    public async Task A_migration_that_names_the_drains_role_finds_it_made()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            DrainRole = "drain",
            Migrate = Installs("create table notes (id uuid primary key, tenant text not null); grant select on notes to drain;"),
        }, Ct);

        Assert.Equal(0L, await ScalarAsync<long>(postgres.Drain!, "select count(*) from levee_audit"));
        // The drains' grants, after the migration, hold the role to their list.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<long>(postgres.Drain!, "select count(*) from notes"))).SqlState);
    }

    [Fact]
    public async Task A_host_started_after_the_fixture_migrated_runs_its_start_checks_on_that_database()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Migrate = Installs("create table notes (id uuid primary key, tenant text not null);"),
            Sql = Levee.EntityFrameworkCore.LeveeSchema.Isolation("notes", "tenant"),
        }, Ct);
        IHost Host<TContext>()
            where TContext : DbContext
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(postgres.App));
            builder.Services.AddLeveePostgres<TContext>();
            return builder.Build();
        }

        using (var migrated = Host<NotesDb>())
        {
            await migrated.StartAsync(Ct);
            await migrated.StopAsync(Ct);
        }
        await postgres.ExecuteAsync("create table drafts (id uuid primary key); grant select on drafts to app;", Ct);
        // Another model: a process checks each model and target once, and NotesDb's passed.
        using var open = Host<LaterNotesDb>();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => open.StartAsync(Ct));

        Assert.Contains("drafts: no forced row-level security", refused.Message, StringComparison.Ordinal);
    }

    private sealed class NotesDb(DbContextOptions<NotesDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Note>(e =>
            {
                e.ToTable("notes");
                e.Property(n => n.Id).HasColumnName("id");
                e.Property(n => n.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class LaterNotesDb(DbContextOptions<LaterNotesDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Note>(e =>
            {
                e.ToTable("notes");
                e.Property(n => n.Id).HasColumnName("id");
                e.Property(n => n.Tenant).HasColumnName("tenant");
            });
    }

    private sealed record Note(Guid Id, string Tenant);

    [Fact]
    public async Task An_app_that_runs_jobs_gets_Oxbows_tables_granted_as_db_grants_jobs_grants_them()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
        }, Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var queued = new NpgsqlCommand("select count(*) from oxbow_job", app);
        await using var migrate = new NpgsqlCommand("delete from oxbow_migration", app);

        Assert.Equal(0L, await queued.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => migrate.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task The_database_has_the_name_the_apps_owner_SQL_gives_it()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Database = "billing",
            Grants = "grant connect on database billing to app;",
        }, Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var database = new NpgsqlCommand("select current_database()", app);
        Assert.Equal("billing", await database.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_fixture_makes_and_grants_the_drains_the_app_declares_and_none_from_a_module_a_drain_reads()
    {
        var events = SharedOptions() with { DrainRole = null, Modules = Levee.Generated.LeveeComposition.Modules };
        await using var composed = await LeveePostgres.StartAsync(events, Ct);
        await using var declared = await LeveePostgres.StartAsync(events with { Plan = Plan(d => d.Login = "drain") }, Ct);
        await using var undeclared = await LeveePostgres.StartAsync(events with { Plan = Plan(null) }, Ct);
        await using var named = await LeveePostgres.StartAsync(events with { DrainRole = "warehouse" }, Ct);

        Assert.Equal(("drain", "warehouse"), (declared.Settings["Postgres:Logins:drain:Username"], named.Settings["Postgres:Logins:drain:Username"]));
        foreach (var drain in new[] { declared.Drain!, named.Drain! })
        {
            Assert.Equal(0L, await ScalarAsync<long>(drain, "select count(*) from levee_audit"));
            Assert.Equal(0L, await ScalarAsync<long>(drain, "select count(*) from levee_event_cursor"));
        }
        foreach (var none in new[] { composed, undeclared })
        {
            Assert.Null(none.Drain);
            Assert.False(none.Settings.ContainsKey("Postgres:Logins:drain:Username"));
        }
    }

    private static LeveeOwnerPlan Plan(Action<DrainOptions>? connect) =>
        LeveeOwnerPlan.Of(new ServiceCollection().AddLeveeOperations(new ConfigurationBuilder().Build(), o =>
        {
            if (connect is not null)
            {
                o.Events(e => e.Drain("warehouse", EventsFrom.Now, _ => throw new InvalidOperationException("Not drained."), connect));
            }
        }));

    [Fact]
    public async Task A_drains_role_named_as_the_apps_is_refused_before_anything_starts()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Modules = Levee.Generated.LeveeComposition.Modules,
            Role = "drain",
            DrainRole = "drain",
        }, Ct));

        Assert.Equal("The drains' role would be drain, which LeveePostgresOptions.Role names too, and a drain reads every scope's audit, which no other "
            + "connection of the app's may. Fix: a role of its own for the drains, LeveePostgresOptions.DrainRole = \"<yourDrainRole>\".", refused.Message);
    }

    private static LeveePostgresOptions SharedOptions(string sql = "") => new()
    {
        Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
        Shared = true,
        Jobs = true,
        DrainRole = "drain",
        Sql = "create table notes (id uuid primary key, tenant text not null);" + sql,
    };

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Shared_starts_take_one_server_each_with_a_database_of_its_own_and_its_logins_on_it()
    {
        await using var first = await LeveePostgres.StartAsync(SharedOptions("insert into notes values (gen_random_uuid(), 'acme');"), Ct);
        await using var second = await LeveePostgres.StartAsync(SharedOptions(), Ct);

        Assert.Equal(first.Settings["Postgres:Port"], second.Settings["Postgres:Port"]);
        Assert.NotEqual(first.Settings["Postgres:Database"], second.Settings["Postgres:Database"]);
        foreach (var login in new[] { second.Owner, second.App, second.Jobs!, second.Drain! })
        {
            await using var connection = new NpgsqlConnection(login);
            await connection.OpenAsync(Ct);
            await using var reached = new NpgsqlCommand("select current_database(), ssl from pg_stat_ssl where pid = pg_backend_pid()", connection);
            await using var row = await reached.ExecuteReaderAsync(Ct);
            Assert.True(await row.ReadAsync(Ct));
            Assert.Equal((second.Settings["Postgres:Database"], true), (row.GetString(0), row.GetBoolean(1)));
        }
        Assert.Equal(1L, await ScalarAsync<long>(first.Owner, "select count(*) from notes"));
        Assert.Equal(0L, await ScalarAsync<long>(second.Owner, "select count(*) from notes"));
    }

    [Fact]
    public async Task A_disposed_shared_start_drops_its_database_and_the_next_start_takes_its_server()
    {
        var first = await LeveePostgres.StartAsync(SharedOptions(), Ct);
        var (port, dropped) = (first.Settings["Postgres:Port"], first.Settings["Postgres:Database"]);
        await first.DisposeAsync();
        await first.DisposeAsync();

        await using var next = await LeveePostgres.StartAsync(SharedOptions(), Ct);

        Assert.Equal(port, next.Settings["Postgres:Port"]);
        Assert.NotEqual(dropped, next.Settings["Postgres:Database"]);
        Assert.Equal(0L, await ScalarAsync<long>(next.Owner, $"select count(*) from pg_database where datname = '{dropped}'"));
    }

    [Fact]
    public async Task A_database_already_under_the_next_name_is_left_alone()
    {
        await using var first = await LeveePostgres.StartAsync(SharedOptions(), Ct);
        var taken = $"levee_{int.Parse(first.Settings["Postgres:Database"]!["levee_".Length..], System.Globalization.CultureInfo.InvariantCulture) + 1}";
        await first.ExecuteAsync($"create database {taken}", Ct);
        var theirs = new NpgsqlConnectionStringBuilder(first.Owner) { Database = taken }.ConnectionString;
        await OwnerSetup.ExecuteAsync(theirs, "create table marker (id int)", Ct);

        await using var next = await LeveePostgres.StartAsync(SharedOptions(), Ct);

        Assert.NotEqual(taken, next.Settings["Postgres:Database"]);
        Assert.Equal(0L, await ScalarAsync<long>(theirs, "select count(*) from marker"));
    }

    [Fact]
    public async Task A_shared_start_while_another_sets_up_takes_a_server_of_its_own()
    {
        var migrating = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var options = new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
        };
        var held = LeveePostgres.StartAsync(options with
        {
            Migrate = async (_, ct) =>
            {
                migrating.SetResult();
                await release.Task.WaitAsync(ct);
            },
        }, Ct);
        await migrating.Task.WaitAsync(Ct);

        await using var other = await LeveePostgres.StartAsync(options, Ct);
        Assert.False(held.IsCompleted);
        release.SetResult();
        await using var first = await held;

        Assert.NotEqual(first.Settings["Postgres:Port"], other.Settings["Postgres:Port"]);
    }

    [Fact]
    public async Task A_shared_server_whose_setup_failed_takes_no_more_starts()
    {
        var options = new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
        };
        string? failedOn = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(options with
        {
            Migrate = (owner, _) =>
            {
                failedOn = new NpgsqlConnectionStringBuilder(owner).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                throw new InvalidOperationException("The migration failed.");
            },
        }, Ct));

        await using var next = await LeveePostgres.StartAsync(options, Ct);

        Assert.NotNull(failedOn);
        Assert.NotEqual(failedOn, next.Settings["Postgres:Port"]);
    }

    [Fact]
    public async Task Shared_with_a_database_named_says_so()
    {
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Database = "billing",
        }, Ct));

        Assert.StartsWith("Shared gives each start a database of its own, named by Levee.Testing, and Database names it \"billing\". Fix:", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scopes_billed_sends_are_read_as_the_apps_role_held_to_that_scope()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            LeveeSchema = false,
            Schema = "billing",
            Migrate = Installs("create schema billing;" + Levee.EntityFrameworkCore.LeveeSchema.Create("billing")),
        }, Ct);
        var (live, test) = (WorkScope.Partitioned("acme", "live"), WorkScope.Partitioned("acme", "test"));
        var at = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
        var (old, refused, resent, unreached, hidden) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (tieFirst, tieSecond) = (new Guid("00000000-0000-7000-8000-000000000001"), new Guid("00000000-0000-7000-8000-000000000002"));
        var (sibling, unscoped, platform) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        string Row(Guid id, TimeSpan after, string? scope, string operation, string provider, string action, string? connection = null, Guid? retryOf = null,
            string? origin = null, string? outcome = null, int? status = null, string? failure = null, bool? reached = null, TimeSpan? elapsed = null) =>
            $"('{id}', '{at + after:O}', {Text(scope)}, 'ada', '{operation}', '{provider}', '{action}', {Text(connection)}, {Text(retryOf?.ToString())}, {Text(origin)}, "
            + $"{Text(outcome)}, {status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}, {Text(failure)}, {reached?.ToString() ?? "null"}, "
            + $"{(outcome is null ? "null" : "1")}, {(elapsed is { } e ? $"'{at + after + e:O}'" : "null")})";
        static string Text(string? value) => value is null ? "null" : $"'{value}'";
        // As the writers leave them: one from before 0.10.0 with no origin or outcome, two endpoints of one provider, a send whose
        // credential was refused and its resend, one that never reached the wire, two recorded at one instant; a sibling subscope's,
        // an unscoped operation's and the platform's.
        await postgres.ExecuteAsync($"""
            insert into billing.levee_billed_send (id, at, scope, subject, operation, provider, action, connection, retry_of, origin, outcome, status, failure,
              may_have_reached, attempts, ended_at)
            values {Row(old, TimeSpan.Zero, live, "meter.read", "meter", "reading")},
              {Row(refused, TimeSpan.FromMinutes(1), live, "areas.find", "hooks", "areas.find", "conn-a", null, "https://a.example", "answered", 401,
                LeveeErrors.ProviderCredentialRefused, true, TimeSpan.FromMilliseconds(250))},
              {Row(resent, TimeSpan.FromMinutes(2), live, "areas.find", "hooks", "areas.find", "conn-b", refused, "https://b.example:8443", "answered", 200, null, true,
                TimeSpan.FromSeconds(1))},
              {Row(unreached, TimeSpan.FromMinutes(3), live, "meter.read", "meter", "reading", null, null, null, "failed", null, "provider.unavailable", false,
                TimeSpan.FromMilliseconds(40))},
              {Row(tieSecond, TimeSpan.FromMinutes(4), live, "meter.read", "meter", "reading")},
              {Row(tieFirst, TimeSpan.FromMinutes(4), live, "meter.read", "meter", "reading")},
              {Row(hidden, TimeSpan.FromMinutes(5), live, "meter.read", "meter", "reading")},
              {Row(sibling, TimeSpan.Zero, test, "meter.read", "meter", "reading")},
              {Row(unscoped, TimeSpan.Zero, "", "meter.read_unscoped", "meter", "reading")},
              {Row(platform, TimeSpan.Zero, null, "meter.read_across", "meter", "reading")};
            -- A policy of the test's own, holding the app's role out of one of the scope's rows (what the read returns, the policies
            -- decide), and out of all of them outside a read-only transaction.
            create policy hides_one on billing.levee_billed_send as restrictive for select
              using (id <> '{hidden}' and current_setting('transaction_read_only') = 'on');
            -- Defaults of the role's that, left as they are, would read another scope's sends or none.
            do $$ begin
              execute format('alter role app in database %I set levee.membered = %L', current_database(), 'on');
              execute format('alter role app in database %I set levee.parent = %L', current_database(), '=org');
            end $$;
            """, Ct);

        var sends = await postgres.BilledSendsAsync(live, Ct);

        BilledSend Send(Guid id, TimeSpan after, string operation, string provider, string action, BilledOutcome outcome = BilledOutcome.Unknown, int? status = null,
            string? failure = null, bool reached = true, TimeSpan? elapsed = null) => new(id, at + after, provider, action, operation, "ada", outcome, status, failure, reached, elapsed);
        Assert.Equal(
            [
                Send(old, TimeSpan.Zero, "meter.read", "meter", "reading"),
                Send(refused, TimeSpan.FromMinutes(1), "areas.find", "hooks", "areas.find", BilledOutcome.Answered, 401, LeveeErrors.ProviderCredentialRefused, true,
                    TimeSpan.FromMilliseconds(250)) with { Connection = "conn-a", Origin = "https://a.example" },
                Send(resent, TimeSpan.FromMinutes(2), "areas.find", "hooks", "areas.find", BilledOutcome.Answered, 200, null, true, TimeSpan.FromSeconds(1))
                    with { Connection = "conn-b", RetryOf = refused, Origin = "https://b.example:8443" },
                Send(unreached, TimeSpan.FromMinutes(3), "meter.read", "meter", "reading", BilledOutcome.Failed, null, "provider.unavailable", false, TimeSpan.FromMilliseconds(40)),
                Send(tieFirst, TimeSpan.FromMinutes(4), "meter.read", "meter", "reading"),
                Send(tieSecond, TimeSpan.FromMinutes(4), "meter.read", "meter", "reading"),
            ],
            sends);
        Assert.Equal([sibling], (await postgres.BilledSendsAsync(test, Ct)).Select(s => s.Id));
        Assert.Equal([unscoped], (await postgres.BilledSendsAsync("", Ct)).Select(s => s.Id));

        // The app's role, not the owner: what it isn't granted, it doesn't read.
        await postgres.ExecuteAsync("revoke select on billing.levee_billed_send from app", Ct);
        var revoked = await Assert.ThrowsAsync<PostgresException>(() => postgres.BilledSendsAsync(live, Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, revoked.SqlState);
    }

    [Fact]
    public async Task A_held_calls_billed_sends_are_read_as_its_holder_reads_them()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            LeveeSchema = false,
            Schema = "billing",
            Migrate = Installs("create schema billing;" + Levee.EntityFrameworkCore.LeveeSchema.Create("billing")),
        }, Ct);
        var scope = WorkScope.Partitioned("acme", "live");
        var (unheld, mine, theirs, every) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        string Row(Guid id, int minute, string? holder, bool everyHolder = false) =>
            $"('{id}', '2026-11-02T09:0{minute}:00Z', '{scope}', 'ada', 'mail.read', 'gmail', 'messages.list', {(holder is null ? "null" : $"'{holder}'")}, {everyHolder})";
        await postgres.ExecuteAsync($"""
            insert into billing.levee_billed_send (id, at, scope, subject, operation, provider, action, holder, every_holder)
            values {Row(unheld, 0, null)}, {Row(mine, 1, "agent:1")}, {Row(theirs, 2, "agent:2")}, {Row(every, 3, null, everyHolder: true)};
            """, Ct);

        var held = await postgres.BilledSendsHoldingAsync(scope, "agent:1", Ct);
        var holdingNone = await postgres.BilledSendsAsync(scope, Ct);

        Assert.Equal([unheld, mine], held.Select(s => s.Id));
        Assert.Equal([unheld], holdingNone.Select(s => s.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => postgres.BilledSendsHoldingAsync(scope, " ", Ct));
    }

    // Oxbow's migrations and Levee's guard after them, as the app's own migrations install them.
    private static readonly string OxbowTables = string.Join("\n", global::Oxbow.OxbowSchema.GetMigrations(0).Select(m => m.Sql)) + "\n" + OxbowSql.Guard();

    /// <summary>The app's own migrations, or its Tool, run as the owner.</summary>
    private static Func<string, CancellationToken, Task> Installs(string sql) => async (owner, ct) =>
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    };

    private static async Task AssertTheAppRunsJobsInLeveesScope(LeveePostgres postgres)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var reads = new NpgsqlCommand("select levee_scope(), (select count(*) from oxbow_job)", app);
        await using var row = await reads.ExecuteReaderAsync(Ct);
        Assert.True(await row.ReadAsync(Ct));
        Assert.Equal(0L, row.GetInt64(1));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Levees_schema_and_Oxbows_each_come_from_the_fixture_or_the_apps_migrations(bool leveeSchema, bool jobsSchema)
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            LeveeSchema = leveeSchema,
            Jobs = true,
            JobsSchema = jobsSchema,
            Migrate = Installs((leveeSchema ? "" : Levee.EntityFrameworkCore.LeveeSchema.Sql) + "\n" + (jobsSchema ? "" : OxbowTables)),
        }, Ct);

        await AssertTheAppRunsJobsInLeveesScope(postgres);
        // Oxbow's job table named for processes' keys, whoever made it.
        await using var owner = new Npgsql.NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var named = new Npgsql.NpgsqlCommand("select count(*) from levee_process_job_table where job_table = 'public.oxbow_job'::regclass", owner);
        Assert.Equal(1L, await named.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Jobs_with_Oxbows_tables_installed_by_nothing_says_so()
    {
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
            JobsSchema = false,
        }, Ct));

        Assert.StartsWith("Jobs is set, but Oxbow's tables aren't there after Migrate. Fix:", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jobs_with_Oxbows_tables_migrated_without_Levees_guard_says_so()
    {
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
            JobsSchema = false,
            Migrate = Installs(string.Join("\n", global::Oxbow.OxbowSchema.GetMigrations(0).Select(m => m.Sql))),
        }, Ct));

        Assert.StartsWith("Jobs is set, but Oxbow's tables aren't held to who enqueues after Migrate. Fix:", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jobs_with_Oxbows_tables_migrated_below_the_version_levee_calls_names_the_migration_to_add()
    {
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
            JobsSchema = false,
            Migrate = Installs(string.Join("\n", global::Oxbow.OxbowSchema.GetMigrations(0, 3).Select(m => m.Sql)) + "\n" + OxbowSql.Guard()),
        }, Ct));

        Assert.StartsWith("Oxbow's queue public.oxbow_job is at schema version 3, and Levee's functions call what version 4 installs", failed.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: as the owner, before the grants, what dotnet levee db schema --jobs prints (LeveeJobsSchema.Create())", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_guard_run_again_leaves_no_earlier_overload_behind()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
        }, Ct);
        // As Levee's first jobs role revision installed it, granted to both roles.
        await postgres.ExecuteAsync("""
            create function public.levee_oxbow_live_job(key bytea) returns bigint language sql as $$ select null::bigint $$;
            grant execute on function public.levee_oxbow_live_job(bytea) to app, jobs;
            """, Ct);

        await postgres.ExecuteAsync(OxbowSql.Guard(), Ct);

        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var left = new NpgsqlCommand("select count(*) from pg_proc where proname = 'levee_oxbow_live_job' and pronargs < 3", owner);
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Jobs_provisions_a_jobs_role_that_reads_the_queue_and_the_app_role_that_enqueues()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Jobs = true,
        }, Ct);
        await postgres.ExecuteAsync("insert into oxbow_job (args, kind) values ('{}', 'elsewhere')", Ct);

        await using var jobs = new NpgsqlConnection(postgres.Jobs);
        await jobs.OpenAsync(Ct);
        await using var queue = new NpgsqlCommand("select count(*) from oxbow_job", jobs);
        Assert.Equal(1L, await queue.ExecuteScalarAsync(Ct));
        await AssertTheAppRunsJobsInLeveesScope(postgres);
    }
}
