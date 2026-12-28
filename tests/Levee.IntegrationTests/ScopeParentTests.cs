using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>An organization's vendor connection: read by each of its projects, in every mode, and by no other organization's.</summary>
internal sealed class OrgConnection
{
    public Guid Id { get; init; }

    public Guid OrganizationId { get; init; }
}

internal sealed class OrgConnectionsDb(DbContextOptions<OrgConnectionsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<OrgConnection>(e =>
        {
            e.ToTable("org_connections");
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.OrganizationId).HasColumnName("organization_id");
        });
    }
}

/// <summary>
/// A parent above the scope's partition (organizations above projects), as the app's own role reaches it: each test in a
/// database of its own, since a schema has one hierarchy.
/// </summary>
public sealed class ScopeParentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Database(string Owner, string App);

    /// <summary>
    /// A database where two organizations' connections were every scope's (<c>ShareAcrossScopes</c>), as the consumer had
    /// them, with a project under each: <paramref name="hierarchy"/> moves them under their parents.
    /// </summary>
    private async Task<Database> DatabaseAsync(Guid acme, Guid globex, Guid rocket, Guid zephyr, bool hierarchy = true)
    {
        var name = $"parents_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id uuid primary key, organization_id uuid not null);
            {LeveeSchema.Shared("projects")}
            create table org_connections (id uuid primary key, organization_id uuid not null);
            {LeveeSchema.Shared("org_connections")}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{rocket}', '{acme}'), ('{zephyr}', '{globex}');
            insert into org_connections values (gen_random_uuid(), '{acme}'), (gen_random_uuid(), '{acme}'), (gen_random_uuid(), '{globex}');
            """);
        if (hierarchy)
        {
            await OwnerAsync(owner, $"""
                {LeveeSchema.ParentIsolation("projects", "organization_id")}
                {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
                {LeveeSchema.ParentIsolation("org_connections", "organization_id")}
                {LeveeSchema.Grants("app")}
                """);
        }
        return new(owner, app);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<object?> OwnerScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>A transaction as the app's role, its scope set as the unit of work sets it, and its parent pinned unless <paramref name="pin"/> is false.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AsAppAsync(string app, string scope, bool platform = false, bool pin = true)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", connection, transaction))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = scope });
            set.Parameters.Add(new NpgsqlParameter { Value = platform ? "on" : "off" });
            await set.ExecuteNonQueryAsync(Ct);
        }
        if (pin)
        {
            await using var pinned = new NpgsqlCommand("select set_config('levee.parent', public.levee_scope_parent_pin(), true)", connection, transaction);
            await pinned.ExecuteNonQueryAsync(Ct);
        }
        return (connection, transaction);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<object?> AppScalarAsync(string app, string scope, string sql, bool platform = false)
    {
        var (connection, transaction) = await AsAppAsync(app, scope, platform);
        await using (connection)
        await using (transaction)
        {
            var answer = await ScalarAsync(connection, transaction, sql);
            await transaction.CommitAsync(Ct);
            return answer;
        }
    }

    private static string Count(Guid? organization = null) =>
        organization is { } org ? $"select count(*) from org_connections where organization_id = '{org}'" : "select count(*) from org_connections";

    [Fact]
    public async Task A_shared_table_moved_under_its_parent_is_read_by_that_parents_partitions_alone()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);

        // A list with no filter of its own, as the consumer's handler had it: the policy is the filter.
        Assert.Equal(2L, await AppScalarAsync(db.App, WorkScope.Partitioned(rocket.ToString(), "live"), Count()));
        Assert.Equal(2L, await AppScalarAsync(db.App, WorkScope.Partitioned(rocket.ToString(), "test"), Count()));
        Assert.Equal(0L, await AppScalarAsync(db.App, WorkScope.Partitioned(rocket.ToString(), "live"), Count(globex)));
        Assert.Equal(1L, await AppScalarAsync(db.App, WorkScope.Partitioned(zephyr.ToString(), "live"), Count()));
        Assert.Equal(0L, await AppScalarAsync(db.App, WorkScope.Partitioned(Guid.NewGuid().ToString(), "live"), Count()));
        Assert.Equal(0L, await AppScalarAsync(db.App, "", Count()));
        Assert.Equal(3L, await AppScalarAsync(db.App, "", Count(), platform: true));
        // Its projects too: a project reads its own organization's, never another's.
        Assert.Equal(0L, await AppScalarAsync(db.App, WorkScope.Partitioned(rocket.ToString(), "live"), $"select count(*) from projects where id = '{zephyr}'"));
        // Granted as its policy is made, as every table Levee's policies hold is, and no more.
        Assert.Equal(true, await OwnerScalarAsync(db.Owner,
            "select bool_and(has_table_privilege('app', 'org_connections', p)) from unnest(array['select', 'insert', 'update', 'delete']) p"));
        Assert.Equal(false, await OwnerScalarAsync(db.Owner, "select has_table_privilege('app', 'org_connections', 'truncate')"));
    }

    [Fact]
    public async Task A_partition_never_writes_its_parents_rows_and_the_platform_does()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        var live = WorkScope.Partitioned(rocket.ToString(), "live");

        var inserted = await Assert.ThrowsAsync<PostgresException>(() => AppScalarAsync(db.App, live, $"insert into org_connections values (gen_random_uuid(), '{acme}')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, inserted.SqlState);
        await AppScalarAsync(db.App, live, $"update org_connections set organization_id = '{globex}' where organization_id = '{acme}'");
        await AppScalarAsync(db.App, live, "delete from org_connections");
        var moved = await Assert.ThrowsAsync<PostgresException>(() => AppScalarAsync(db.App, live, $"insert into projects values (gen_random_uuid(), '{acme}')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, moved.SqlState);
        await AppScalarAsync(db.App, live, $"update projects set organization_id = '{globex}' where id = '{rocket}'");
        Assert.Equal(2L, await AppScalarAsync(db.App, live, Count()));
        Assert.Equal(acme.ToString(), await OwnerScalarAsync(db.Owner, $"select parent from levee_scope_parent where partition = '{rocket}'"));

        await AppScalarAsync(db.App, "", $"insert into org_connections values (gen_random_uuid(), '{acme}')", platform: true);
        Assert.Equal(3L, await AppScalarAsync(db.App, live, Count()));
    }

    [Fact]
    public async Task A_transactions_parent_is_pinned_as_it_opens_and_a_move_reaches_the_next()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        var live = WorkScope.Partitioned(rocket.ToString(), "live");

        var (pinned, inPinned) = await AsAppAsync(db.App, live);
        var (unpinned, inUnpinned) = await AsAppAsync(db.App, live, pin: false);
        await using (pinned)
        await using (unpinned)
        {
            Assert.Equal(2L, await ScalarAsync(pinned, inPinned, Count()));
            // A Host from before this release pins nothing: it looks its parent up, statement by statement.
            Assert.Equal(2L, await ScalarAsync(unpinned, inUnpinned, Count()));
            Assert.EndsWith($"|{acme}", (string)(await ScalarAsync(pinned, inPinned, "select public.levee_read_generations()"))!, StringComparison.Ordinal);

            await AppScalarAsync(db.App, "", $"update projects set organization_id = '{globex}' where id = '{rocket}'", platform: true);

            Assert.Equal(2L, await ScalarAsync(pinned, inPinned, Count(acme)));
            Assert.Equal(0L, await ScalarAsync(pinned, inPinned, Count(globex)));
            Assert.Equal(1L, await ScalarAsync(unpinned, inUnpinned, Count(globex)));
            await inPinned.CommitAsync(Ct);
            await inUnpinned.CommitAsync(Ct);
        }

        Assert.Equal(0L, await AppScalarAsync(db.App, live, Count(acme)));
        Assert.Equal(1L, await AppScalarAsync(db.App, live, Count(globex)));
        // A read kept under acme isn't answered under globex: the generation names the parent it read as.
        Assert.EndsWith($"|{globex}", (string)(await AppScalarAsync(db.App, live, "select public.levee_read_generations()"))!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_mapping_follows_every_write_to_the_table_that_names_the_parents()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        async Task<string> Mapping() => (string)(await OwnerScalarAsync(db.Owner,
            "select coalesce(string_agg(partition || '>' || parent, ',' order by partition), '') from levee_scope_parent"))!;
        string Pair(Guid partition, Guid parent) => $"{partition}>{parent}";
        string Expected(params (Guid Partition, Guid Parent)[] pairs) =>
            string.Join(",", pairs.Select(p => Pair(p.Partition, p.Parent)).Order(StringComparer.Ordinal));

        // Backfilled as the parents were declared, past the table's own policy.
        Assert.Equal(Expected((rocket, acme), (zephyr, globex)), await Mapping());

        var comet = Guid.NewGuid();
        await AppScalarAsync(db.App, "", $"insert into projects values ('{comet}', '{acme}')", platform: true);
        Assert.Equal(Expected((rocket, acme), (zephyr, globex), (comet, acme)), await Mapping());

        // Two rows' parents swapped in one statement, then a partition renamed: each maps as it ends.
        await AppScalarAsync(db.App, "", $"""
            update projects set organization_id = case id when '{rocket}'::uuid then '{globex}'::uuid else '{acme}'::uuid end where id in ('{rocket}', '{zephyr}')
            """, platform: true);
        Assert.Equal(Expected((rocket, globex), (zephyr, acme), (comet, acme)), await Mapping());
        var renamed = Guid.NewGuid();
        await AppScalarAsync(db.App, "", $"update projects set id = '{renamed}' where id = '{comet}'", platform: true);
        Assert.Equal(Expected((rocket, globex), (zephyr, acme), (renamed, acme)), await Mapping());

        await AppScalarAsync(db.App, "", $"delete from projects where id = '{renamed}'", platform: true);
        Assert.Equal(Expected((zephyr, acme), (rocket, globex)), await Mapping());

        // A change the statement doesn't name, made by the app's own trigger, still reaches the mapping.
        await OwnerAsync(db.Owner, $"""
            create function move_on_touch() returns trigger language plpgsql as $$ begin new.organization_id := '{acme}'; return new; end $$;
            create trigger move_on_touch before update on projects for each row execute function move_on_touch();
            """);
        await AppScalarAsync(db.App, "", $"update projects set id = id where id = '{rocket}'", platform: true);
        Assert.Equal(Expected((zephyr, acme), (rocket, acme)), await Mapping());

        await OwnerAsync(db.Owner, "truncate projects");
        Assert.Equal("", await Mapping());
    }

    [Fact]
    public async Task Parents_are_declared_once_on_a_table_that_holds_them()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr, hierarchy: false);
        async Task<string> Refused(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner, sql))).MessageText;

        await OwnerAsync(db.Owner, """
            create table loose (id uuid primary key, org uuid not null);
            create table nullable (id uuid primary key, org uuid);
            create table repeated (id uuid not null, org uuid not null);
            create table texts (id uuid primary key, organization_id text not null);
            """);
        Assert.Contains("not held by forced row-level security", await Refused(LeveeSchema.ScopeParents("loose", "id", "org")), StringComparison.Ordinal);
        await OwnerAsync(db.Owner, LeveeSchema.Shared("nullable") + LeveeSchema.Shared("repeated") + LeveeSchema.ParentIsolation("loose", "org"));
        Assert.Contains("must both be not null", await Refused(LeveeSchema.ScopeParents("nullable", "id", "org")), StringComparison.Ordinal);
        Assert.Contains("isn't unique by itself", await Refused(LeveeSchema.ScopeParents("repeated", "id", "org")), StringComparison.Ordinal);

        await OwnerAsync(db.Owner, LeveeSchema.ParentIsolation("projects", "organization_id") + LeveeSchema.ScopeParents("projects", "id", "organization_id"));
        Assert.Contains("already names each partition's parent", await Refused(LeveeSchema.ScopeParents("loose", "id", "org")), StringComparison.Ordinal);
        // A parent's table whose column could spell one parent otherwise.
        Assert.Contains("isn't the type of", await Refused(LeveeSchema.ParentIsolation("texts", "organization_id")), StringComparison.Ordinal);
        // A policy of the app's own beside Levee's would admit what Levee's refuses.
        await OwnerAsync(db.Owner, "create policy everyone on org_connections for select using (true);");
        Assert.Contains("has policies of its own (everyone)", await Refused(LeveeSchema.ParentIsolation("org_connections", "organization_id")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_answer_isnt_replayed_to_a_retry_that_reads_as_another_parent()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        var live = WorkScope.Partitioned(rocket.ToString(), "live");
        const string claim = "select public.levee_idempotency_claim('ada', 'connections.use', 'k-1', '\\x01'::bytea, true)::text";

        var (connection, transaction) = await AsAppAsync(db.App, live);
        await using (connection)
        await using (transaction)
        {
            Assert.Contains("claimed", (string)(await ScalarAsync(connection, transaction, claim))!, StringComparison.Ordinal);
            await ScalarAsync(connection, transaction, "select public.levee_idempotency_complete('ada', 'connections.use', 'k-1', '\"acme-answer\"', interval '1 hour')");
            await transaction.CommitAsync(Ct);
        }
        Assert.Contains("acme-answer", (string)(await AppScalarAsync(db.App, live, claim))!, StringComparison.Ordinal);

        await AppScalarAsync(db.App, "", $"update projects set organization_id = '{globex}' where id = '{rocket}'", platform: true);

        var retried = (string)(await AppScalarAsync(db.App, live, claim))!;
        Assert.Contains("\"replayed\"", retried, StringComparison.Ordinal);
        Assert.DoesNotContain("acme-answer", retried, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Moving_a_shared_table_under_its_parent_drops_what_was_kept_of_it()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr, hierarchy: false);
        await OwnerAsync(db.Owner, $"""
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            {LeveeSchema.Grants("app")}
            """);
        var live = WorkScope.Partitioned(rocket.ToString(), "live");
        var before = (string)(await AppScalarAsync(db.App, live, "select public.levee_read_generations()"))!;

        await OwnerAsync(db.Owner, LeveeSchema.ParentIsolation("org_connections", "organization_id") + LeveeSchema.Grants("app"));

        Assert.NotEqual(before, (string)(await AppScalarAsync(db.App, live, "select public.levee_read_generations()"))!);
        Assert.Equal(2L, await AppScalarAsync(db.App, live, Count()));
    }

    [Fact]
    public async Task The_unit_of_work_pins_the_parent_and_the_hosts_start_holds_the_table_that_names_it()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        IHost Build()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddDbContext<OrgConnectionsDb>(o => o.UseNpgsql(db.App));
            builder.Services.AddLeveePostgres<OrgConnectionsDb>();
            return builder.Build();
        }

        using (var host = Build())
        {
            await host.StartAsync(Ct);
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(WorkScope.Partitioned(rocket.ToString(), "test"), ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            var context = scope.ServiceProvider.GetRequiredService<OrgConnectionsDb>();
            Assert.Equal($"={acme}", await context.Database.SqlQueryRaw<string>("select current_setting('levee.parent') as \"Value\"").SingleAsync(Ct));
            Assert.Equal(2, await context.Set<OrgConnection>().CountAsync(Ct));
            await host.StopAsync(Ct);
        }

        await OwnerAsync(db.Owner, "alter table projects disable trigger levee_scope_parent_update");
        using var refused = Build();
        var refusal = await Record.ExceptionAsync(() => refused.StartAsync(Ct));
        Assert.Contains("its trigger levee_scope_parent_update is missing, disabled", refusal?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_trigger_moving_the_row_it_wrote_is_mapped_as_the_row_ends()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        // Its nested update maps globex first; the insert's own statement, ending after it, must not map back what it inserted.
        await OwnerAsync(db.Owner, $"""
            create function reparent() returns trigger language plpgsql as $$ begin update projects set organization_id = '{globex}' where id = new.id; return null; end $$;
            create trigger reparent after insert on projects for each row execute function reparent();
            """);
        var comet = Guid.NewGuid();
        await AppScalarAsync(db.App, "", $"insert into projects values ('{comet}', '{acme}')", platform: true);

        Assert.Equal(globex.ToString(), await OwnerScalarAsync(db.Owner, $"select parent from levee_scope_parent where partition = '{comet}'"));
        Assert.Equal(0L, await AppScalarAsync(db.App, WorkScope.Partitioned(comet.ToString(), "live"), Count(acme)));
        Assert.Equal(1L, await AppScalarAsync(db.App, WorkScope.Partitioned(comet.ToString(), "live"), Count(globex)));

        // One that deletes the row it inserted leaves nothing mapped.
        await OwnerAsync(db.Owner, """
            drop trigger reparent on projects;
            create function vanish() returns trigger language plpgsql as $$ begin delete from projects where id = new.id; return null; end $$;
            create trigger vanish after insert on projects for each row execute function vanish();
            """);
        var gone = Guid.NewGuid();
        await AppScalarAsync(db.App, "", $"insert into projects values ('{gone}', '{acme}')", platform: true);
        Assert.Equal(0L, await OwnerScalarAsync(db.Owner, $"select count(*) from levee_scope_parent where partition = '{gone}'"));
    }

    [Fact]
    public async Task A_parents_table_typed_otherwise_is_refused_whichever_is_declared_first()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr, hierarchy: false);
        // Isolated before the parents are declared, when there's no parent column yet to compare it with.
        await OwnerAsync(db.Owner, "create table numbered (id uuid primary key, organization_id text not null);" + LeveeSchema.ParentIsolation("numbered", "organization_id"));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(db.Owner,
            LeveeSchema.ParentIsolation("projects", "organization_id") + LeveeSchema.ScopeParents("projects", "id", "organization_id")));
        Assert.Contains("numbered.organization_id is text, not uuid", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_hosts_start_refuses_a_table_naming_the_parents_that_a_partition_could_write_or_a_trigger_that_wouldnt_fire()
    {
        var (acme, globex, rocket, zephyr) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var db = await DatabaseAsync(acme, globex, rocket, zephyr);
        async Task<string> Problems() => (string)(await OwnerScalarAsync(db.Owner, "select coalesce(string_agg(p, '; '), '') from levee_scope_parents_problems() p"))!;
        Assert.Equal("", await Problems());

        // A policy keeps its name and admits a partition's write: held by what it says, not what it's called.
        await OwnerAsync(db.Owner, "alter policy levee_parent_write on projects using (levee_platform() or levee_scope() <> '') with check (levee_platform() or levee_scope() <> '')");
        Assert.Contains("its policy levee_parent_write admits a write to more than the platform", await Problems(), StringComparison.Ordinal);
        await OwnerAsync(db.Owner, "alter policy levee_parent_write on projects using (levee_platform()) with check (levee_platform())");
        Assert.Equal("", await Problems());
        // Read once a statement, as Levee's installers write it, and read as the Host's start does, as the runtime role, by a
        // session that quotes every identifier too.
        async Task<string> AppProblems(string session = "") => (string)(await AppScalarAsync(db.App, "",
            $"{session}select coalesce(string_agg(p, '; '), '') from levee_scope_parents_problems() p"))!;
        await OwnerAsync(db.Owner, ReadOnce.Alter("levee_parent_write", "projects", ReadOnce.Platform)
            + ReadOnce.Alter("levee_parent_read", "projects", ReadOnce.Owns("organization_id", ReadOnce.Parent), check: false));
        Assert.Equal("", await AppProblems());
        Assert.Equal("", await AppProblems("set local quote_all_identifiers = on; "));
        await OwnerAsync(db.Owner, ReadOnce.Alter("levee_parent_write", "projects", $"{ReadOnce.Platform} or levee_scope() <> ''"));
        Assert.Contains("its policy levee_parent_write admits a write to more than the platform", await AppProblems(), StringComparison.Ordinal);
        await OwnerAsync(db.Owner, "alter policy levee_parent_write on projects using (levee_platform()) with check (levee_platform())");

        // A trigger that fires on a replica alone never fires in an ordinary session.
        await OwnerAsync(db.Owner, "alter table projects enable replica trigger levee_scope_parent_update");
        Assert.Contains("its trigger levee_scope_parent_update is missing, disabled, fires on a replica alone", await Problems(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("alpha.6.1")]
    [InlineData("alpha.6.2")]
    public async Task An_earlier_installation_upgrades_to_parents_twice_over(string release)
    {
        var name = $"parents_up_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, LeveeSchema.Grants("app"));

        Assert.Equal(true, await OwnerScalarAsync(owner, "select has_function_privilege('app', 'public.levee_parent()', 'execute')"));
        Assert.Equal(false, await OwnerScalarAsync(owner, "select has_function_privilege('app', 'public.levee_scope_parent_sync()', 'execute')"));
        Assert.Equal(false, await OwnerScalarAsync(owner, "select has_table_privilege('app', 'public.levee_scope_parent', 'select')"));
    }
}
