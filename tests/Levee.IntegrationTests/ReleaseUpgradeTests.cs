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
/// A release's installation as its own CLI printed it (<c>Upgrades/&lt;release&gt;</c>), brought up to date as the changelog
/// says, is the one this release installs: every table, column, constraint, index, policy, trigger, function and grant
/// Levee and Oxbow keep, alike. A release adds its predecessor's snapshot here.
/// </summary>
public sealed class ReleaseUpgradeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.9.1")]
    [InlineData("0.10.0")]
    public async Task An_installation_of_the_release_before_upgraded_twice_and_granted_is_what_this_release_installs(string release)
    {
        var fresh = await InstalledAsync("fresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Grants);
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var upgraded = await InstalledAsync("upgraded",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(upgraded, LeveeSchema.Upgrade());
        await OwnerAsync(upgraded, LeveeSchema.Upgrade());
        await OwnerAsync(upgraded, PostgresFixture.Grants);

        var made = await CatalogAsync(fresh);
        var brought = await CatalogAsync(upgraded);

        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }

    /// <summary>
    /// 0.11.0 changed how a drain reads (in passes, past a transaction still running) on columns and a trigger its upgrade
    /// adds: an installation 0.10.0 made, its drain started then and its drain's role granted only then, drains by passes
    /// once the owner upgrades.
    /// </summary>
    [Fact]
    public async Task A_drain_started_on_0_10_0_reads_past_a_running_transaction_once_upgraded_as_the_role_0_10_0_granted()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.10.0");
        var owner = await InstalledAsync("drained",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct) + "\n" + await File.ReadAllTextAsync(Path.Combine(upgrades, "drain.sql"), Ct));
        var database = new NpgsqlConnectionStringBuilder(owner).Database;
        var (sink, name) = (new RecordingDrain(), "upgraded");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.App) { Database = database }.ConnectionString));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs()
            .AddLeveeEvents(name, EventsFrom.Now, _ => sink, o => o.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = database }.ConnectionString);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await drains.RunAsync(name, Ct);

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Grants);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var slow = await connection.BeginTransactionAsync(Ct);
        await using (var write = new NpgsqlCommand(Written("slow"), connection, slow))
        {
            await write.ExecuteNonQueryAsync(Ct);
        }
        await OwnerAsync(owner, $"begin; {Written("fast")} commit;");
        await drains.RunAsync(name, Ct);

        Assert.Equal(["fast"], sink.Events.Select(e => e.Scope));

        await slow.CommitAsync(Ct);
        await drains.RunAsync(name, Ct);
        await drains.RunAsync(name, Ct);

        Assert.Equal(["fast", "slow"], sink.Events.Select(e => e.Scope));
    }

    private static string Written(string scope) =>
        $"select set_config('levee.scope', '{scope}', true); select levee_audit_write('{Guid.CreateVersion7()}', '{scope}', 'ada@{scope}', 'probe.fast', '{{}}'::jsonb);";

    private async Task<string> InstalledAsync(string kind, string schema, string grants)
    {
        var name = $"release_{kind}_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, "do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;");
        await OwnerAsync(owner, schema);
        await OwnerAsync(owner, SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await OwnerAsync(owner, grants);
        return owner;
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // ACLs sorted, since an aclitem[]'s order is the order its grants ran in.
    private const string Catalog = """
        select line from (
          select format('relation %s kind=%s rls=%s forced=%s acl=%s', c.relname, c.relkind, c.relrowsecurity, c.relforcerowsecurity,
              (select string_agg(x::text, ',' order by x::text) from unnest(c.relacl) x))
            from pg_class c where c.relnamespace = 'public'::regnamespace
          union all
          select format('column %s.%s %s notnull=%s default=%s acl=%s', c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
              pg_get_expr(d.adbin, d.adrelid), (select string_agg(x::text, ',' order by x::text) from unnest(a.attacl) x))
            from pg_class c join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
            left join pg_attrdef d on d.adrelid = c.oid and d.adnum = a.attnum
            where c.relnamespace = 'public'::regnamespace and c.relkind in ('r', 'p', 'v', 'm')
          union all
          select format('constraint %s.%s %s', conrelid::regclass, conname, pg_get_constraintdef(oid))
            from pg_constraint where connamespace = 'public'::regnamespace
          union all
          select format('index %s', indexdef) from pg_indexes where schemaname = 'public'
          union all
          select format('policy %s.%s %s %s %s using=%s check=%s', tablename, policyname, permissive, roles, cmd, qual, with_check)
            from pg_policies where schemaname = 'public'
          union all
          select format('trigger %s enabled=%s', pg_get_triggerdef(t.oid), t.tgenabled)
            from pg_trigger t join pg_class c on c.oid = t.tgrelid where c.relnamespace = 'public'::regnamespace and not t.tgisinternal
          union all
          select format('function %s returns=%s definer=%s config=%s body=%s acl=%s', p.oid::regprocedure, pg_get_function_result(p.oid), p.prosecdef,
              p.proconfig, md5(pg_get_functiondef(p.oid)), (select string_agg(x::text, ',' order by x::text) from unnest(p.proacl) x))
            from pg_proc p where p.pronamespace = 'public'::regnamespace and p.prokind in ('f', 'p')
          union all
          select format('schema acl=%s', (select string_agg(x::text, ',' order by x::text) from unnest(n.nspacl) x))
            from pg_namespace n where n.nspname = 'public'
        ) lines(line) order by line
        """;

    private static async Task<HashSet<string>> CatalogAsync(string owner)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(Catalog, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var lines = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Ct))
        {
            lines.Add(reader.GetString(0));
        }
        return lines;
    }
}
