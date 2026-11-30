using Examples.Tool;
using Npgsql;

namespace Examples.Tests;

/// <summary>The docs' Tool, run as a deploy runs it, against a database with nothing in it but its roles, then again.</summary>
public sealed class ToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

        await OwnerWork.RunAsync(owner, "app", "jobs", [], Ct);

        await using var version = new NpgsqlCommand("select max(version) from oxbow_migration", connection);
        Assert.Equal(Oxbow.OxbowSchema.LatestVersion, (int)(await version.ExecuteScalarAsync(Ct))!);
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

        await OwnerWork.RunAsync(owner, "app", "jobs", ["first-operator", "ops-1"], Ct);
        // A second first operator is no first: the table isn't empty, so nothing is added outside the platform.
        await OwnerWork.RunAsync(owner, "app", "jobs", ["first-operator", "ops-2"], Ct);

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
