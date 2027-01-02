using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// An installation from alpha.6.5, brought up to date as the changelog says (<c>LeveeSchema.Upgrade</c>, Oxbow's guard,
/// then the grants): a Host whose jobs declare a discard starts only once all three have run, and an instance of alpha.6.5
/// still running records its billed sends through the writer it has.
/// </summary>
public sealed class JobEndUpgradeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_host_with_discards_starts_only_once_the_installation_and_its_guard_are_upgraded()
    {
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(Ct);
        var owner = tls.Verified(container.GetConnectionString());
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.6.5");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await AsOwner(SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(owner) { Username = "jobs", Password = "jobs" }.ConnectionString;
        IHost Build(bool declares = true)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration["Sample:BannedWords"] = "list";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddDataProtection();
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs)).AddLeveeJobs();
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            if (!declares)
            {
                builder.Services.AddSingleton(new JobEndsUsed(new OperationCatalog([])));
            }
            return builder.Build();
        }
        async Task<string> StartAsync()
        {
            using var host = Build();
            var refused = await Record.ExceptionAsync(() => host.StartAsync(Ct));
            if (refused is null)
            {
                await host.StopAsync(Ct);
            }
            return refused?.ToString() ?? "";
        }

        // Oxbow's step of the deploy, without which this release's Host doesn't start at all.
        await AsOwner(PostgresFixture.OxbowUpgrade);
        var before = await StartAsync();
        // A Host whose catalog declares no discard settles nothing where the schema keeps no ends.
        using (var undeclared = Build(declares: false))
        {
            await undeclared.Services.GetRequiredService<JobEndings>().SettleAsync(Ct);
        }
        await AsOwner(PostgresFixture.SchemaUpgrade + "\n" + LeveeSchema.Modules(Levee.Generated.LeveeComposition.Modules));
        await AsOwner(LeveeJobsSchema.Upgrade());
        await AsOwner(PostgresFixture.ModulesAlone);
        var guardStale = await StartAsync();
        await AsOwner(PostgresFixture.Grants);
        var after = await StartAsync();

        Assert.Contains("probe.inbound_relay_or_mark, probe.send_message, jobs' operations, and EndedProcessWithDiscard, GivingUp, processes' inputs, declare a discard, and public's Levee schema has no levee_job_end or its functions",
            before, StringComparison.Ordinal);
        Assert.Contains("probe.inbound_relay_or_mark, probe.send_message, jobs' operations, declare a discard, and Oxbow's attempt guard holds a process's attempt alone", guardStale, StringComparison.Ordinal);
        Assert.Equal("", after);

        // An instance of alpha.6.5 still running: its writer, which names no job, granted and recording.
        await using var alpha65 = new NpgsqlConnection(app);
        await alpha65.OpenAsync(Ct);
        await using var tx = await alpha65.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", alpha65, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using (var begin = new NpgsqlCommand(
            "select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000065', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading', null, null)", alpha65, tx))
        {
            await begin.ExecuteScalarAsync(Ct);
        }
        await tx.CommitAsync(Ct);
        await using var read = new NpgsqlConnection(owner);
        await read.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand("select coalesce(job_id::text, 'none') from levee_billed_send where id = '0190a1b2-0000-7000-8000-000000000065'", read);
        Assert.Equal("none", await kept.ExecuteScalarAsync(Ct));
    }

    /// <summary>Upgraded twice in a schema of its own: what's there is kept, and nothing is made twice.</summary>
    [Fact]
    public async Task The_upgrade_runs_again_in_a_schema_of_its_own()
    {
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        await using var connection = new NpgsqlConnection(container.GetConnectionString());
        await connection.OpenAsync(Ct);
        foreach (var sql in (string[])["create schema levee; create role app login password 'app';", LeveeSchema.Create("levee"), LeveeSchema.Grants("app", "levee"),
            LeveeSchema.Upgrade("levee"), LeveeSchema.Upgrade("levee")])
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var made = new NpgsqlCommand("""
            select count(*) filter (where p.proname like 'levee_job_end%')::text || '|' || count(*) filter (where p.proname = 'levee_billed_send_begin')::text
              || '|' || has_function_privilege('app', 'levee.levee_job_end_succeed(regclass, bigint, timestamptz)', 'execute')::text
              || '|' || has_function_privilege('app', 'levee.levee_job_end_reach(regclass, bigint, timestamptz)', 'execute')::text
              || '|' || has_function_privilege('app', 'levee.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint)', 'execute')::text
            from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = 'levee'
            """, connection);
        Assert.Equal("16|6|true|true|true", await made.ExecuteScalarAsync(Ct));
    }
}
