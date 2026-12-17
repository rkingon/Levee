using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A session with <c>standard_conforming_strings</c> off, where a plain literal's backslash escapes what follows: Levee's SQL
/// reads a backslash the same either way, so a founding's probe, the start's reach of the runtime role and the grants'
/// allow-list each match what they say, a literal <c>_</c>, <c>%</c> or <c>\</c> no wildcard, a schema named <c>pgx</c> none of
/// Postgres's own.
/// </summary>
public sealed class StandardConformingStringsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A database of its own whose sessions read strings as before standard_conforming_strings: the owner's and the app's.</summary>
    private async Task<(string Owner, string App)> NonConformingAsync()
    {
        var name = $"strings_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await PostgresFixture.ExecuteOnAsync(owner, $"alter database {name} set standard_conforming_strings = off; alter database {name} set escape_string_warning = off;");
        return (owner, app);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>
    /// A partition holding <c>_</c>, <c>%</c> or <c>\</c> is written where a subscope of its own is, and not where only a wildcard
    /// would have matched another's.
    /// </summary>
    [Fact]
    public async Task A_foundings_probe_reads_a_partitions_key_as_it_is_written()
    {
        var (owner, _) = await NonConformingAsync();
        await PostgresFixture.ExecuteOnAsync(owner, """
            insert into levee_billed_send (id, at, scope, subject, operation, provider, action)
            select gen_random_uuid(), now(), s, 'ada', 'probe.send', 'lingo', 'translate' from unnest(array['a_c:live', 'ab:live', E'x\\y:live', 'p%q:live']) s;
            """);

        Assert.Equal("t|f|t|f|f|t|f", await ScalarAsync(owner, """
            select concat_ws('|', levee_partition_written('a_c'), levee_partition_written('a_'), levee_partition_written(E'x\\y'), levee_partition_written(E'x\\'),
              levee_partition_written('a%'), levee_partition_written('p%q'), levee_partition_written('p_q'))
            """));
    }

    /// <summary>The start refuses a table of a schema named <c>pgx</c> the runtime role reaches unheld, as it would any other.</summary>
    [Fact]
    public async Task The_starts_reach_holds_a_schema_named_as_postgreses_are()
    {
        var (owner, app) = await NonConformingAsync();
        await PostgresFixture.ExecuteOnAsync(owner, "create schema pgx; create table pgx.reports (id uuid primary key); grant usage on schema pgx to app; grant select on pgx.reports to app;");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();

        var problems = await new IsolationAtStart<SampleDbContext>().ProblemsAsync(scope.ServiceProvider, Ct);

        Assert.Contains(problems, p => p.Contains("pgx.reports", StringComparison.Ordinal));
    }

    /// <summary>Levee's grants refuse a role that reaches a table of a schema named <c>pgx</c> through PUBLIC, which no reset takes back.</summary>
    [Fact]
    public async Task The_grants_hold_a_schema_named_as_postgreses_are()
    {
        var (owner, _) = await NonConformingAsync();
        await PostgresFixture.ExecuteOnAsync(owner, "create schema pgx; create table pgx.reports (id uuid primary key); grant usage on schema pgx to public; grant select on pgx.reports to public;");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.Grants("app")));

        Assert.Contains("pgx.reports", refused.MessageText, StringComparison.Ordinal);
    }
}
