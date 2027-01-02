using Examples.Tool;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Examples.Tests;

/// <summary>The docs' Tool, run as a deploy runs it, against a database with nothing in it but its roles, then again.</summary>
public sealed class ToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The owner's data source as the Tool's host makes it under dotnet levee dev: in Development, whose container speaks no TLS.</summary>
    private static NpgsqlDataSource Owner(string connectionString)
    {
        var owner = new NpgsqlConnectionStringBuilder(connectionString);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Postgres:Host"] = owner.Host,
            ["Postgres:Port"] = owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = owner.Database,
            ["Postgres:Logins:owner:Username"] = owner.Username,
            ["Postgres:Logins:owner:Password"] = owner.Password,
        }).Build();
        return LeveeDataSource.Create(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development }, "owner");
    }

    /// <summary>
    /// A Tool has no Host's start to refuse at, so the owner's data source is refused as it's made, before anything connects:
    /// outside Development, anything but verified TLS. Its environment is its host's.
    /// </summary>
    [Theory]
    [InlineData("Production", "Prefer", true)]
    [InlineData("Production", "Require", true)]
    [InlineData("Staging", "VerifyCA", true)]
    [InlineData("Development", "Disable", false)]
    public async Task The_tool_refuses_an_unverified_owners_connection_outside_Development_before_it_connects(string environment, string mode, bool refused)
    {
        // The Tool's own output, run on its own runtime config: this test's directory holds ASP.NET Core's, not the Tool's.
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var tool = Path.Combine(output.Parent!.Parent!.Parent!.Parent!.FullName, "Examples.Tool", "bin", output.Parent.Name, output.Name, "Examples.Tool.dll");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet", [tool])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["DOTNET_ENVIRONMENT"] = environment,
                // Nothing listens here: a run that isn't refused fails to connect instead.
                ["Postgres__Host"] = "127.0.0.1",
                ["Postgres__Port"] = "1",
                ["Postgres__Database"] = "app",
                ["Postgres__SslMode"] = mode,
                ["Postgres__Logins__owner__Username"] = "postgres",
                ["Postgres__Logins__owner__Password"] = "postgres",
            },
        };
        using var run = System.Diagnostics.Process.Start(start)!;
        var said = await run.StandardError.ReadToEndAsync(Ct) + await run.StandardOutput.ReadToEndAsync(Ct);
        await run.WaitForExitAsync(Ct);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Equal(refused, said.Contains("Outside Development every connection to the database is verified TLS, and these aren't", StringComparison.Ordinal));
        Assert.Equal(refused, said.Contains($"the owner login's data source: SSL Mode={mode}", StringComparison.Ordinal));
    }

    /// <summary>
    /// An installation this Tool's 0.14 made (<c>Upgrades/0.14.0</c>), used as 0.14 ran it, its sign-in store holding a guest's
    /// merge 0.14 decided and didn't finish: the Tool refuses before its first migration, so every history stays 0.14's and
    /// 0.14's roles go on as before; settled in place, as 0.14's finisher would, the same database takes the Tool, twice.
    /// </summary>
    [Fact]
    public async Task A_0_14_installation_with_a_merge_it_left_unfinished_is_refused_untouched_then_settled_and_upgraded_in_place()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await ExecuteAsync(owner, "create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls; "
            + "create role identity login password 'identity' nosuperuser nobypassrls;");
        await ExecuteAsync(owner, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0", "installation.sql"), Ct));
        await ExecuteAsync(owner, """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into notes ("Id", "Tenant", "Text", "CreatedAt") values (gen_random_uuid(), 'acme', 'kept', now());
            commit;
            insert into identity.levee_guests (subject, created_at, member, proof, decided_at) values ('g1', now(), 'ada', 'email:ada@example.test', now());
            """);
        var (app, identity) = (Login(owner, "app"), Login(owner, "identity"));
        var before = await HistoriesAsync(owner);

        InvalidOperationException refused;
        await using (var source = Owner(owner))
        {
            refused = await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct));
        }
        var afterRefusal = await HistoriesAsync(owner);
        var unmigrated = await ScalarAsync(owner, "select to_regclass('identity.levee_guest_moves') is null");
        var readOn = await NotesAsync(app);
        var settled = await ExecuteAsync(owner,
            "update identity.levee_guests set promoted_at = now(), deleted_at = now() where subject = 'g1' and member = 'ada' and promoted_at is null and deleted_at is null");
        await using (var source = Owner(owner))
        {
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct);
        }
        var upgraded = await HistoriesAsync(owner);
        await using (var source = Owner(owner))
        {
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct);
        }
        await ExecuteAsync(identity, """
            insert into identity.levee_guest_moves (id, guest, guest_session, member, client, state, created_at, expires_at)
            values ('move-after-the-upgrade', 'g', 's', 'm', 'funnel', 'pending', now(), now() + interval '1 hour')
            """);

        Assert.Contains("(g1)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, afterRefusal);
        Assert.Equal(true, unmigrated);
        Assert.Equal(1L, readOn);
        Assert.Equal(1, settled);
        Assert.Equal((before.App + ",20261213120000_CredentialLeads,20261214120000_LeveeModules,20261214130000_ConsentAttempts,20261216000000_ReadOncePolicies,20261223000000_AgentDriveConnections,20261230061248_Customers,20270102000000_Agreements",
            before.Identity + ",20261216000000_WebSessions,20261217000000_GuestMoves,20261218000000_ClientHeld,20261219000000_SignInChallenges,20261220000000_ChallengeLifecycle,20261228000000_StaffChoices,20261231000000_VendorCodes,20270101000000_AccountEndings", before.Server), upgraded);
        Assert.Equal(upgraded, await HistoriesAsync(owner));
        Assert.Equal(1L, await NotesAsync(app));
        // A link's key and a native app's proof 0.14 kept on a guest are gone with them.
        Assert.Equal("used_at", await ScalarAsync(owner, """
            select string_agg(column_name, ',') from information_schema.columns where table_schema = 'identity' and table_name = 'levee_guests'
              and (column_name like 'return%' or column_name like 'handoff%' or column_name in ('keeps', 'used_at'))
            """));
        Assert.Equal(1L, await ScalarAsync(identity, "select count(*) from identity.levee_guest_moves"));
    }

    private static string Login(string owner, string role) => new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = role }.ConnectionString;

    /// <summary>The app's migrations and the sign-in store's two, each in order.</summary>
    private static async Task<(string App, string Identity, string Server)> HistoriesAsync(string owner) =>
        ((string)(await ScalarAsync(owner, """select string_agg("MigrationId", ',' order by "MigrationId") from public."__EFMigrationsHistory" """))!,
            (string)(await ScalarAsync(owner, """select string_agg("MigrationId", ',' order by "MigrationId") from identity.levee_identity_users_migrations"""))!,
            (string)(await ScalarAsync(owner, """select string_agg("MigrationId", ',' order by "MigrationId") from identity.levee_identity_server_migrations"""))!);

    /// <summary>The notes the app's role reads in acme's scope, as its Host reads them.</summary>
    private static async Task<object?> NotesAsync(string app) =>
        await ScalarAsync(app, "begin; select set_config('levee.scope', 'acme', true); select count(*) from notes; commit;");

    /// <summary>The rows the statements changed.</summary>
    private static async Task<int> ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>The last statement's first value.</summary>
    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var read = await command.ExecuteReaderAsync(Ct);
        object? last = null;
        do
        {
            if (read.FieldCount > 0 && await read.ReadAsync(Ct))
            {
                last = read.GetValue(0);
            }
        }
        while (await read.NextResultAsync(Ct));
        return last;
    }

    /// <summary>A queue an earlier Oxbow made: the Tool takes it to this release's version before Levee's guard goes over it.</summary>
    [Fact]
    public async Task The_tool_brings_an_earlier_oxbows_queue_up_to_this_release_first()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var earlier = Oxbow.OxbowSchema.LatestVersion - 1;
        await using (var setup = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls;\n"
            + string.Join("\n", Oxbow.OxbowSchema.GetMigrations(0, earlier).Select(m => m.Sql)), connection))
        {
            await setup.ExecuteNonQueryAsync(Ct);
        }

        await using (var source = Owner(owner))
        {
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct);
        }

        await using var version = new NpgsqlCommand("select max(version) from oxbow_migration", connection);
        Assert.Equal(Oxbow.OxbowSchema.LatestVersion, (int)(await version.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task The_tool_seeds_an_empty_unparented_tenants_first_member_and_keeps_a_membership_already_there()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var roles = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls;", connection);
            await roles.ExecuteNonQueryAsync(Ct);
        }

        await using (var source = Owner(owner))
        {
            // begin-snippet: tool-verb-test
            // The Tool's own code, run in process as a deploy runs it (this project references the Tool): the deploy's every
            // step, then the verb, twice, as every deploy reruns it.
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "ada"], Ct);
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "ada"], Ct);
            await using (var connection = await source.OpenConnectionAsync(Ct))
            await using (var member = await connection.BeginTransactionAsync(Ct))
            {
                await LeveeOwner.GrantMembershipAsync(member, "globex", "bo", ["member"], Ct);
                await member.CommitAsync(Ct);
            }
            // Already a member there, so the verb makes no owner of them.
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "globex", "bo"], Ct);
            // A tenant with a member gets no second owner from the Tool, and a verb short of its subject runs nothing.
            await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "acme", "cy"], Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "initech"], Ct));
            // end-snippet
            // Nor does a partition whose members are its parent's.
            await using (var connection = await source.OpenConnectionAsync(Ct))
            await using (var parent = new NpgsqlCommand("insert into levee_scope_parent (partition, parent) values ('hooli', 'org-1')", connection))
            {
                await parent.ExecuteNonQueryAsync(Ct);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-member", "hooli", "dee"], Ct));
        }

        await using var check = new NpgsqlConnection(owner);
        await check.OpenAsync(Ct);
        await using var state = new NpgsqlCommand("select string_agg(partition || ':' || subject || ':' || array_to_string(declared_roles, ','), ',' order by partition) from levee_membership", check);
        Assert.Equal("acme:ada:owner,globex:bo:member", await state.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task The_tool_sets_up_a_fresh_database_seeds_its_first_operator_and_runs_again_as_a_deploy()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var roles = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls;", connection);
            await roles.ExecuteNonQueryAsync(Ct);
        }

        await using (var source = Owner(owner))
        {
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-operator", "ops-1"], Ct);
            // A second first operator is no first: the table isn't empty, so nothing is added outside the platform.
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, ["first-operator", "ops-2"], Ct);
        }

        await using var check = new NpgsqlConnection(owner);
        await check.OpenAsync(Ct);
        await using var state = new NpgsqlCommand("""
            select (select count(*) from operators) + (select count(*) from operators where "Subject" = 'ops-1') - 1,
              has_table_privilege('app', 'operators', 'select'),
              has_column_privilege('app', 'oxbow_job', 'args', 'insert'),
              has_table_privilege('jobs', 'oxbow_job', 'update')
            """, check);
        await using var read = await state.ExecuteReaderAsync(Ct);
        Assert.True(await read.ReadAsync(Ct));
        Assert.Equal((1L, true, true, true), (read.GetInt64(0), read.GetBoolean(1), read.GetBoolean(2), read.GetBoolean(3)));
    }

    /// <summary>Every policy of Levee's on the app's tables, by name, and how many of them read each call once a statement and how many still once a row.</summary>
    private const string PolicyForms = """
        select count(*) || '|' || count(*) filter (where pg_get_expr(p.polqual, p.polrelid) ~ '\( SELECT levee_(platform|holders_any)\(\)'
            and coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '( SELECT levee_platform()') ~ '\( SELECT levee_(platform|holders_any)\(\)')
          || '|' || count(*) filter (where (select o.o_using from levee_policy_read_once(p.oid) o) is not null)
        from pg_policy p join pg_class c on c.oid = p.polrelid
        where c.relname not like 'levee\_%' and p.polname in ('levee_scope', 'levee_partition_read', 'levee_partition_write', 'levee_parent_read',
          'levee_parent_write', 'levee_shared_write', 'levee_platform_only', 'levee_holder')
        """;

    /// <summary>
    /// The Tool run twice, as two deploys: on a fresh database, then on one whose policies are put back as 0.17.2 wrote them and
    /// whose release migration is undone, as a 0.17.2 installation is before its first 0.18 deploy. Each time, every policy of
    /// Levee's on the app's tables reads each call once a statement, none once a row, and a tenant reads its own notes alone.
    /// </summary>
    [Fact]
    public async Task The_tool_run_twice_leaves_every_policy_reading_each_call_once_a_statement_fresh_and_upgraded()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var roles = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls;", connection);
            await roles.ExecuteNonQueryAsync(Ct);
        }
        async Task<object?> ScalarAsync(string connectionString, string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync(Ct);
        }
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = "app", Password = "app" }.ConnectionString;
        async Task DeployTwiceAsync()
        {
            await using var source = Owner(owner);
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct);
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", [], null, null, [], Ct);
        }

        await DeployTwiceAsync();
        await ScalarAsync(owner, """
            select set_config('levee.platform', 'on', false);
            insert into notes values (gen_random_uuid(), 'acme', 'kept', now()), (gen_random_uuid(), 'globex', 'kept', now());
            """);
        var fresh = ((string)(await ScalarAsync(owner, PolicyForms))!).Split('|');
        // As 0.17.2 wrote each: every call of Levee's evaluated again for each row, its parent's alone in a subquery.
        await ScalarAsync(owner, """
            do $$
            declare r record;
            declare v_using text;
            begin
              for r in select c.oid::regclass as relation, p.polname, pg_get_expr(p.polqual, p.polrelid) as qual, p.polwithcheck is not null as checked
                       from pg_policy p join pg_class c on c.oid = p.polrelid
                       where c.relname not like 'levee\_%' and pg_get_expr(p.polqual, p.polrelid) like '%( SELECT levee_%' loop
                v_using := replace(replace(replace(r.qual, '( SELECT levee_platform() AS levee_platform)', 'levee_platform()'),
                  '( SELECT levee_holders_any() AS levee_holders_any)', 'levee_holders_any()'),
                  '( SELECT NULLIF(levee_parent(), ''''::text) AS "nullif")', 'NULLIF(( SELECT levee_parent() AS levee_parent), ''''::text)');
                v_using := regexp_replace(v_using, '\( SELECT (NULLIF\([^"]*\)) AS "nullif"\)', '\1', 'g');
                execute format('alter policy %I on %s using (%s)', r.polname, r.relation, v_using) || case when r.checked then format(' with check (%s)', v_using) else '' end;
              end loop;
            end $$;
            delete from "__EFMigrationsHistory" where "MigrationId" = '20261216000000_ReadOncePolicies';
            """);
        var before = ((string)(await ScalarAsync(owner, PolicyForms))!).Split('|');
        await DeployTwiceAsync();

        Assert.True(int.Parse(fresh[0], System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Equal(new[] { fresh[0], fresh[0], "0" }, fresh);
        Assert.Equal(new[] { fresh[0], "0", fresh[0] }, before);
        Assert.Equal(string.Join('|', fresh), await ScalarAsync(owner, PolicyForms));
        await using var tenant = new NpgsqlConnection(app);
        await tenant.OpenAsync(Ct);
        await using var read = await tenant.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 'acme', true)", tenant, read))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var notes = new NpgsqlCommand("select count(*) from notes", tenant, read);
        Assert.Equal(1L, await notes.ExecuteScalarAsync(Ct));
    }
}
