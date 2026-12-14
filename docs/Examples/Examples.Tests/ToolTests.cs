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
    /// A sign-in store 0.14 left with a guest's merge decided and unfinished: the Tool refuses before its first migration, so the
    /// app's schema is the one 0.14 runs on and 0.14 can finish it; settled, the Tool runs.
    /// </summary>
    [Fact]
    public async Task The_tool_refuses_an_upgrade_this_release_cant_finish_before_it_migrates_anything()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        var owner = container.GetConnectionString();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        // The rows the check reads, as 0.14's store keeps them.
        await using (var setup = new NpgsqlCommand("""
            create role app login password 'app' nosuperuser nobypassrls; create role jobs login password 'jobs' nosuperuser nobypassrls;
            create schema identity;
            create table identity.levee_guests (subject text primary key, member text, decided_at timestamptz, promoted_at timestamptz, deleted_at timestamptz);
            insert into identity.levee_guests values ('g1', 'ada', now(), null, null);
            """, connection))
        {
            await setup.ExecuteNonQueryAsync(Ct);
        }

        InvalidOperationException refused;
        await using (var source = Owner(owner))
        {
            refused = await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, [], Ct));
        }
        await using var migrated = new NpgsqlCommand("""select to_regclass('public."__EFMigrationsHistory"') is not null""", connection);
        var appMigrated = (bool)(await migrated.ExecuteScalarAsync(Ct))!;
        await using (var settle = new NpgsqlCommand("drop schema identity cascade", connection))
        {
            await settle.ExecuteNonQueryAsync(Ct);
        }
        await using (var source = Owner(owner))
        {
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, [], Ct);
        }

        Assert.Contains("(g1)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
        Assert.False(appMigrated);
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
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, [], Ct);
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
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "acme", "ada"], Ct);
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "acme", "ada"], Ct);
            await using (var connection = await source.OpenConnectionAsync(Ct))
            await using (var member = await connection.BeginTransactionAsync(Ct))
            {
                await LeveeOwner.GrantMembershipAsync(member, "globex", "bo", "member", Ct);
                await member.CommitAsync(Ct);
            }
            // Already a member there, so the verb makes no owner of them.
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "globex", "bo"], Ct);
            // A tenant with a member gets no second owner from the Tool, and a verb short of its subject runs nothing.
            await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "acme", "cy"], Ct));
            await Assert.ThrowsAsync<ArgumentException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "initech"], Ct));
            // Nor does a partition whose members are its parent's.
            await using (var connection = await source.OpenConnectionAsync(Ct))
            await using (var parent = new NpgsqlCommand("insert into levee_scope_parent (partition, parent) values ('hooli', 'org-1')", connection))
            {
                await parent.ExecuteNonQueryAsync(Ct);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-member", "hooli", "dee"], Ct));
        }

        await using var check = new NpgsqlConnection(owner);
        await check.OpenAsync(Ct);
        await using var state = new NpgsqlCommand("select string_agg(partition || ':' || subject || ':' || role, ',' order by partition) from levee_membership", check);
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
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-operator", "ops-1"], Ct);
            // A second first operator is no first: the table isn't empty, so nothing is added outside the platform.
            await OwnerWork.RunAsync(source, "app", "jobs", "identity", null, null, ["first-operator", "ops-2"], Ct);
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
}
