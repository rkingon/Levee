using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Fact]
    public async Task A_table_is_reachable_by_the_app_only_once_row_level_security_holds_it()
    {
        // After the grants, as a later migration would add it: in public, and in a schema of its own.
        await postgres.ExecuteAsync("""
            create table plain_rows (id uuid primary key, tenant text not null);
            create schema reporting;
            create table reporting.totals (id uuid primary key, tenant text not null);
            """);
        try
        {
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            async Task<string?> Read(string table)
            {
                await using var read = new NpgsqlCommand($"select count(*) from {table}", connection);
                try
                {
                    await read.ExecuteScalarAsync(Ct);
                    return null;
                }
                catch (PostgresException e)
                {
                    return e.SqlState;
                }
            }

            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Read("plain_rows"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Read("reporting.totals"));

            await postgres.ExecuteAsync(LeveeSchema.Isolation("plain_rows", "tenant") + LeveeSchema.Isolation("reporting.totals", "tenant"));

            Assert.Null(await Read("plain_rows"));
            Assert.Null(await Read("reporting.totals"));
        }
        finally
        {
            await postgres.ExecuteAsync("drop table plain_rows; drop schema reporting cascade;");
        }
    }

    [Fact]
    public async Task The_migration_history_is_the_owners_alone()
    {
        await postgres.ExecuteAsync("""create table if not exists "__EFMigrationsHistory" ("MigrationId" text primary key, "ProductVersion" text not null);"""
            + PostgresFixture.Grants);
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var forge = new NpgsqlCommand("""insert into "__EFMigrationsHistory" values ('20990101000000_Forged', '10.0.0')""", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => forge.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task A_table_the_context_maps_without_a_policy_fails_closed_until_it_has_one()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("create table ledger (id uuid primary key, tenant text not null)", owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<LedgerDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<LedgerDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        async Task Begin()
        {
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(Begin);
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var isolate = new NpgsqlCommand(LeveeSchema.Isolation("ledger", "tenant"), owner);
            await isolate.ExecuteNonQueryAsync(Ct);
        }
        await Begin();

        Assert.Contains("ledger: no forced row-level security with a policy", refused.Message, StringComparison.Ordinal);
    }

    private sealed record Ledger(Guid Id, string Tenant);

    [Fact]
    public async Task A_table_reached_by_any_mapping_is_checked()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create table split_main (id uuid primary key, tenant text not null);
                create table split_detail (id uuid primary key, note text);
                create table viewed (id uuid primary key, tenant text not null);
                create view viewed_v as select * from viewed;
                create view viewed_invoker_v with (security_invoker = true) as select * from viewed;
                grant select on viewed_v, viewed_invoker_v to app;
                create schema by_path;
                grant usage on schema by_path to app;
                create table by_path.found_by_path (id uuid primary key, tenant text not null);
                grant select on by_path.found_by_path to app;
                """ + LeveeSchema.Isolation("split_main", "tenant") + LeveeSchema.Isolation("viewed", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            Assert.Contains("split_detail", await Refusal<SplitDb>(postgres.App), StringComparison.Ordinal);
            // The fixture's owner is a superuser, as a container's is: a plain view reads every row.
            Assert.Contains("viewed_v: a view that reads with its owner's rights", await Refusal<ViewedDb>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("found_by_path", await Refusal<PathDb>(new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = "by_path,public" }.ConnectionString), StringComparison.Ordinal);
            await postgres.ExecuteAsync("drop table split_detail; drop view viewed_v; drop schema by_path cascade;");
            Assert.Null(await RefusalOrNull<InvokerViewedDb>(postgres.App));
        }
        finally
        {
            // What's left unprotected would fail every other context's check, as it would an app's.
            await postgres.ExecuteAsync("drop table if exists split_detail; drop view if exists viewed_v; drop schema if exists by_path cascade;");
        }
    }

    [Fact]
    public async Task A_table_the_app_role_reaches_is_checked_though_no_context_maps_it()
    {
        // Raw SQL reaches it by name: its rows are as open as a mapped table's would be.
        await postgres.ExecuteAsync("create table unmapped_rows (id uuid primary key, tenant text not null); grant select on unmapped_rows to app;");
        try
        {
            Assert.Contains("unmapped_rows: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table unmapped_rows;");
        }
    }

    [Fact]
    public async Task A_table_the_app_role_reaches_off_its_search_path_is_checked()
    {
        // Schema-qualified SQL reaches it whatever the search path says.
        await postgres.ExecuteAsync("create schema off_path; grant usage on schema off_path to app; create table off_path.rows (id uuid primary key, tenant text not null); grant select on off_path.rows to app;");
        try
        {
            Assert.Contains("off_path.rows: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop schema off_path cascade;");
        }
    }

    [Fact]
    public async Task A_role_row_level_security_doesnt_bind_is_refused()
    {
        // The fixture's owner is a superuser, as a container's default user is.
        Assert.Contains("is a superuser", await Refusal<MapsNothingDb>(postgres.Owner), StringComparison.Ordinal);

        await postgres.ExecuteAsync("create table owned_rows (id uuid primary key, tenant text not null);" + LeveeSchema.Isolation("owned_rows", "tenant")
            + "alter table owned_rows owner to app;");
        try
        {
            Assert.Contains("owns owned_rows", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table owned_rows;");
        }
    }

    private string Login(string role) => new NpgsqlConnectionStringBuilder(postgres.App)
    {
        Username = role, Password = "audit"
    }.ConnectionString;

    private static IHost BuildWithoutJobs<T>(string connection, Logs? logs = null) where T : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<T>(o => o.UseNpgsql(connection));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<T>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private sealed class PingDb(DbContextOptions<PingDb> options) : DbContext(options);

    [Fact]
    public async Task The_first_dispatch_refuses_bypass_and_inherited_ownership_and_accepts_the_repaired_role()
    {
        // Granted as it should be, then changed: Grants refuses a role that bypasses row-level security, so this is drift the
        // first dispatch must catch.
        await postgres.ExecuteAsync("create role review_guard_app login password 'audit'; create role review_guard_owner; " +
            "create schema review_guard; " + LeveeSchema.Create("review_guard") + LeveeSchema.Grants("review_guard_app", "review_guard")
            + "alter role review_guard_app bypassrls;");

        async Task Refuses(string connection, string reason)
        {
            using var logs = new Logs();
            using var host = BuildWithoutJobs<PingDb>(connection, logs);
            var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReviewPing(), new SystemPrincipal("guard-review"), Ct);
            Assert.False(result.IsSuccess);
            Assert.Contains(logs.Entries, e => e.Exception is InvalidOperationException && e.Exception.Message.Contains(reason, StringComparison.Ordinal));
        }

        await Refuses(postgres.Owner, "is a superuser");
        await Refuses(Login("review_guard_app"), "bypasses row-level security");
        await postgres.ExecuteAsync("alter role review_guard_app nobypassrls; alter table review_guard.levee_audit owner to review_guard_owner; " +
            "grant review_guard_owner to review_guard_app;");
        await Refuses(Login("review_guard_app"), "owns review_guard.levee_audit");
        await postgres.ExecuteAsync("revoke review_guard_owner from review_guard_app;");
        using var fixedHost = BuildWithoutJobs<PingDb>(Login("review_guard_app"));
        var ok = await fixedHost.Services.GetRequiredService<Dispatcher>().SendAsync(new ReviewPing(), new SystemPrincipal("guard-review"), Ct);
        Assert.True(ok.IsSuccess, ok.Error?.Message);
    }

    [Fact]
    public async Task A_refused_grants_script_changes_nothing()
    {
        await postgres.ExecuteAsync("create role atomic_candidate; create role atomic_group; grant atomic_group to atomic_candidate;");

        // Run as one statement by its own design, whatever the client's autocommit.
        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants("atomic_candidate")));

        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from information_schema.role_table_grants where grantee = 'atomic_candidate'"));
    }

    [Fact]
    public async Task Grants_and_the_jobs_beside_them_hold_together_and_leave_a_callers_transaction_its_own()
    {
        await postgres.ExecuteAsync("create role together_candidate;");

        // Oxbow's half fails: Levee's half is undone with it.
        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(
            LeveeSchema.Grants("together_candidate", "public", then: "grant select on no_such_queue to together_candidate;")));
        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));

        // Inside a caller's transaction it commits nothing of its own: the caller's rollback undoes it.
        await postgres.ExecuteAsync("begin; create table together_marker (id int);" + LeveeSchema.Grants("together_candidate", "public", then: null) + "rollback;");
        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_class where relname = 'together_marker'"));
    }

    [Theory]
    [InlineData("reach_group")]
    [InlineData("pg_read_all_data")]
    public async Task Grants_fail_on_a_role_the_runtime_role_belongs_to(string group)
    {
        var app = $"reach_member_{group}";
        await postgres.ExecuteAsync($"create role {app};" + (group == "reach_group" ? "create role reach_group;" : "") + $"grant {group} to {app};");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants(app)));

        Assert.Contains($"belongs to {group}", refused.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("insert on reach_public.levee_audit", "reach_public.levee_audit", 0)]
    [InlineData("truncate on reach_public.held", "reach_public.held", 0)]
    [InlineData("references (id) on reach_public.held", "reach_public.held", 0)]
    [InlineData("maintain on reach_public.held", "reach_public.held", 170000)]
    public async Task Grants_fail_on_what_the_role_reaches_through_public_beyond_what_its_tables_allow(string privilege, string named, int since)
    {
        if (await postgres.CountAsync("select current_setting('server_version_num')::bigint") < since)
        {
            Assert.Skip($"{privilege.Split(' ')[0]} is a privilege from Postgres {since / 10000}.");
        }
        var app = "reach_public_" + privilege.Split(' ')[0];
        await postgres.ExecuteAsync($"create schema if not exists reach_public; create role {app};");
        if (await postgres.CountAsync("select count(*) from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = 'reach_public' and p.proname = 'levee_scope'") == 0)
        {
            await postgres.ExecuteAsync(LeveeSchema.Create("reach_public") + "create table reach_public.held (id int, tenant text);"
                + LeveeSchema.Isolation("reach_public.held", "tenant", schema: "reach_public"));
        }
        await postgres.ExecuteAsync($"grant {privilege} to public;");
        try
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants(app, "reach_public")));

            Assert.Contains(named, refused.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync($"revoke {privilege} from public;");
        }
    }

    [Fact]
    public async Task A_table_named_like_oxbows_is_checked_as_the_apps()
    {
        await postgres.ExecuteAsync("create table oxbow_notes (id uuid primary key, tenant text not null); grant select on oxbow_notes to app;");
        try
        {
            Assert.Contains("oxbow_notes: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oxbow_notes;");
        }
    }

    private sealed class MapsNothingDb(DbContextOptions<MapsNothingDb> options) : DbContext(options);

    [Fact]
    public async Task Oxbows_tables_without_AddLeveeOxbow_are_refused_with_registering_it_as_the_fix()
    {
        var refused = await Refusal<NoOxbowDb>(postgres.App, oxbow: false);

        Assert.Contains("Oxbow's tables are installed but the app doesn't register Oxbow", refused, StringComparison.Ordinal);
        Assert.Contains("oxbow_job: no forced row-level security", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: register it where the app composes, services.AddLeveeOxbow(jobs) (Levee.Oxbow, on the jobs role's data source), or drop Oxbow's tables", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("EnableScopeIsolation", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_table_beside_unregistered_oxbow_still_gets_isolate_or_share()
    {
        await postgres.ExecuteAsync("create table oxbow_jobs_mine (id uuid primary key, tenant text not null); grant select on oxbow_jobs_mine to app;");
        try
        {
            var refused = await Refusal<NoOxbowBesideAppDb>(postgres.App, oxbow: false);
            var (apps, oxbows) = (refused[..refused.IndexOf("Oxbow's tables", StringComparison.Ordinal)], refused[refused.IndexOf("Oxbow's tables", StringComparison.Ordinal)..]);

            // Oxbow's by name, not by prefix: a table merely named like its own is the app's to isolate.
            Assert.Contains("oxbow_jobs_mine: no forced row-level security", apps, StringComparison.Ordinal);
            Assert.Contains("EnableScopeIsolation(table, column)", apps, StringComparison.Ordinal);
            Assert.DoesNotContain("oxbow_job:", apps, StringComparison.Ordinal);
            Assert.Contains("oxbow_job: no forced row-level security", oxbows, StringComparison.Ordinal);
            Assert.DoesNotContain("oxbow_jobs_mine", oxbows, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oxbow_jobs_mine;");
        }
    }

    [Fact]
    public async Task Default_named_oxbow_tables_beside_an_oxbow_registered_elsewhere_get_isolate_or_share()
    {
        // Registered under another prefix, Oxbow is registered: "doesn't register Oxbow" would be false.
        var refused = await Refusal<OxbowElsewhereDb>(postgres.App, configure: o => o.TablePrefix = "elsewhere_");

        Assert.Contains("oxbow_job: no forced row-level security", refused, StringComparison.Ordinal);
        Assert.Contains("EnableScopeIsolation(table, column)", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("doesn't register Oxbow", refused, StringComparison.Ordinal);
    }

    private sealed class OxbowElsewhereDb(DbContextOptions<OxbowElsewhereDb> options) : DbContext(options);

    [Fact]
    public void The_tables_named_as_unregistered_oxbows_are_the_ones_its_schema_installs()
    {
        var services = new ServiceCollection();
        services.AddLeveeOxbow(postgres.JobsSource);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(UnregisteredOxbow.Tables.Order(StringComparer.Ordinal), provider.GetRequiredService<OwnedRelations>().Names.Order(StringComparer.Ordinal));
    }

    private sealed class NoOxbowDb(DbContextOptions<NoOxbowDb> options) : DbContext(options);

    private sealed class NoOxbowBesideAppDb(DbContextOptions<NoOxbowBesideAppDb> options) : DbContext(options);

    [Fact]
    public async Task A_view_is_judged_by_what_it_reads_down_to_the_tables()
    {
        // An owner that is neither a superuser nor bypasses row-level security: the shape production should have.
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create role reader_owner nologin nosuperuser nobypassrls;
                create table raw_rows (id uuid primary key, tenant text not null);
                create table hidden_rows (id uuid primary key, tenant text not null);
                create table held_rows (id uuid primary key, tenant text not null);
                create table loose_rows (id uuid primary key, tenant text not null);
                alter table loose_rows enable row level security;
                create view over_hidden with (security_invoker = true) as select * from hidden_rows;
                create view over_held with (security_invoker = on) as select * from held_rows;
                create materialized view frozen_rows as select * from held_rows;
                create view over_loose as select * from loose_rows;
                alter table loose_rows owner to reader_owner;
                alter view over_loose owner to reader_owner;
                grant select on raw_rows, hidden_rows, held_rows, loose_rows, over_hidden, over_held, frozen_rows, over_loose to app;
                """ + LeveeSchema.Isolation("held_rows", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            Assert.Contains("raw_rows: no forced row-level security", await Refusal<ReadsRawRows>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("hidden_rows: no forced row-level security", await Refusal<ReadsOverHidden>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("frozen_rows: a materialized view", await Refusal<ReadsFrozen>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("loose_rows: no forced row-level security", await Refusal<ReadsOverLoose>(postgres.App), StringComparison.Ordinal);
            await postgres.ExecuteAsync("drop view over_loose, over_hidden; drop materialized view frozen_rows; drop table raw_rows, hidden_rows, loose_rows;");
            Assert.Null(await RefusalOrNull<ReadsOverHeld>(postgres.App));
        }
        finally
        {
            await postgres.ExecuteAsync("""
                drop view if exists over_loose, over_hidden; drop materialized view if exists frozen_rows;
                drop table if exists raw_rows, hidden_rows, loose_rows;
                """);
        }
    }

    [Fact]
    public async Task Each_target_a_context_reaches_is_checked_on_its_own()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create schema target_a; create schema target_b;
                grant usage on schema target_a, target_b to app;
                create table target_a.things (id uuid primary key, tenant text not null);
                grant select on target_a.things to app;
                """ + LeveeSchema.Isolation("target_a.things", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        string On(string schema) => new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = schema }.ConnectionString;

        // The same context type, checked once against target_a, then sent to target_b by its options.
        Assert.Null(await RefusalOrNull<ThingsDb>(On("target_a")));
        Assert.Contains("things: doesn't exist yet", await Refusal<ThingsDb>(On("target_b")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Isolation_holds_on_a_table_and_column_named_as_EF_maps_them()
    {
        await postgres.ExecuteAsync("""
            create table "Tickets" ("Id" uuid primary key, "TeamId" text not null);
            create schema "Support";
            create table "Support"."Tickets" ("Id" uuid primary key, "TeamId" text not null);
            create table tickets (id uuid primary key, team_id text not null);
            """ + LeveeSchema.Isolation("Tickets", "TeamId") + LeveeSchema.Isolation("Support.Tickets", "TeamId")
            + LeveeSchema.Isolation("tickets", "team_id"));
        try
        {
            foreach (var (table, column) in new[] { ("\"Tickets\"", "\"TeamId\""), ("\"Support\".\"Tickets\"", "\"TeamId\""), ("tickets", "team_id") })
            {
                await AsAppAsync("acme", $"insert into {table} values (gen_random_uuid(), 'acme')");
                var outside = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("acme", $"insert into {table} values (gen_random_uuid(), 'globex')"));
                Assert.Contains("row-level security", outside.MessageText, StringComparison.Ordinal);
                Assert.Equal(1L, await AsAppAsync("acme", $"select count(*) from {table} where {column} = 'acme'"));
                Assert.Equal(0L, await AsAppAsync("globex", $"select count(*) from {table}"));
            }
            // The start check finds each one's policy, however it's named.
            Assert.Null(await RefusalOrNull<TicketsDb>(postgres.App));
            Assert.Null(await RefusalOrNull<SupportTicketsDb>(postgres.App));
            Assert.Null(await RefusalOrNull<SnakeTicketsDb>(postgres.App));
        }
        finally
        {
            await postgres.ExecuteAsync("""drop table "Tickets", tickets; drop schema "Support" cascade;""");
        }
    }

    [Fact]
    public async Task A_shared_append_only_table_named_as_EF_maps_it_holds()
    {
        await postgres.ExecuteAsync("""create table "PriceLists" ("Id" uuid primary key, "Name" text not null);"""
            + LeveeSchema.Shared("PriceLists") + LeveeSchema.AppendOnly("PriceLists"));
        try
        {
            await AsAppAsync("", """insert into "PriceLists" values (gen_random_uuid(), 'standard')""", platform: true);
            Assert.Equal(1L, await AsAppAsync("acme", """select count(*) from "PriceLists" """));
            await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("acme", """insert into "PriceLists" values (gen_random_uuid(), 'mine')"""));
            var changed = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("", """update "PriceLists" set "Name" = 'other'""", platform: true));
            Assert.Contains("PriceLists is append-only", changed.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("""drop table "PriceLists";""");
        }
    }

    [Theory]
    [InlineData("tick\"ets", "team_id")]
    [InlineData("a.b.c", "team_id")]
    [InlineData("tickets; drop table x", "team_id")]
    [InlineData("tickets", "team id")]
    [InlineData("tickets", "\"TeamId\"")]
    [InlineData("", "team_id")]
    [InlineData("Tickets\n", "team_id")]
    [InlineData("tickets", "TeamId\n")]
    public void A_name_Levee_cant_quote_is_refused(string table, string column)
    {
        var refused = Assert.Throws<ArgumentException>(() => LeveeSchema.Isolation(table, column));
        Assert.Contains("Fix: pass the name as the model maps it", refused.Message, StringComparison.Ordinal);
        if (column == "team_id")
        {
            Assert.Throws<ArgumentException>(() => LeveeSchema.Shared(table));
            Assert.Throws<ArgumentException>(() => LeveeSchema.AppendOnly(table));
        }
    }

    /// <summary>One statement as the app's role, in a transaction of the given scope.</summary>
    private async Task<object?> AsAppAsync(string scope, string sql, bool platform = false)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var transaction = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, transaction))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = scope });
            set.Parameters.Add(new NpgsqlParameter { Value = platform ? "on" : "" });
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, app, transaction);
        var result = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return result;
    }

    private sealed record Ticket(Guid Id, string TeamId);

    private sealed class TicketsDb(DbContextOptions<TicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ticket>().ToTable("Tickets");
    }

    private sealed class SupportTicketsDb(DbContextOptions<SupportTicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ticket>().ToTable("Tickets", "Support");
    }

    private sealed class SnakeTicketsDb(DbContextOptions<SnakeTicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ticket>(e =>
            {
                e.ToTable("tickets");
                e.Property(w => w.Id).HasColumnName("id");
                e.Property(w => w.TeamId).HasColumnName("team_id");
            });
    }

    private abstract class ReadsDb(DbContextOptions options, string view) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToView(view);
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ReadsRawRows(DbContextOptions<ReadsRawRows> options) : ReadsDb(options, "raw_rows");

    private sealed class ReadsOverHidden(DbContextOptions<ReadsOverHidden> options) : ReadsDb(options, "over_hidden");

    private sealed class ReadsOverHeld(DbContextOptions<ReadsOverHeld> options) : ReadsDb(options, "over_held");

    private sealed class ReadsFrozen(DbContextOptions<ReadsFrozen> options) : ReadsDb(options, "frozen_rows");

    private sealed class ReadsOverLoose(DbContextOptions<ReadsOverLoose> options) : ReadsDb(options, "over_loose");

    private async Task<string> Refusal<TContext>(string connection, bool oxbow = true, Action<OxbowOptions>? configure = null) where TContext : DbContext =>
        await RefusalOrNull<TContext>(connection, oxbow, configure) ?? throw new InvalidOperationException($"{typeof(TContext).Name} passed.");

    private async Task<string?> RefusalOrNull<TContext>(string connection, bool oxbow = true, Action<OxbowOptions>? configure = null) where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(connection));
        // No catalog: its versioned operations name roots these contexts don't map, which start would refuse first.
        builder.Services.AddLeveePostgres<TContext>();
        // The fixture's database has Oxbow's queue, granted to the app: its tables are Oxbow's once Levee.Oxbow says so.
        if (oxbow)
        {
            builder.Services.AddLeveeOxbow(postgres.JobsSource, configure);
        }
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        using var host = builder.Build();
        // The Host's start refuses it, not its first operation.
        try
        {
            await host.StartAsync(Ct);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
        await host.StopAsync(Ct);
        return null;
    }

    private sealed class Split
    {
        public Guid Id { get; init; }
        public string Tenant { get; init; } = "";
        public string? Note { get; init; }
    }

    private sealed class SplitDb(DbContextOptions<SplitDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Split>(e =>
            {
                e.ToTable("split_main").SplitToTable("split_detail", t => t.Property(s => s.Note).HasColumnName("note"));
                e.Property(s => s.Id).HasColumnName("id");
                e.Property(s => s.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ViewedDb(DbContextOptions<ViewedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("viewed").ToView("viewed_v");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class InvokerViewedDb(DbContextOptions<InvokerViewedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("viewed").ToView("viewed_invoker_v");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class PathDb(DbContextOptions<PathDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("found_by_path");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class LedgerDb(DbContextOptions<LedgerDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("ledger");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }
}
