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
public sealed class ReleaseUpgradeTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.9.1")]
    [InlineData("0.10.0")]
    [InlineData("0.11.0")]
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

    /// <summary>
    /// 0.12.0 retires a grant its row no longer names: a grant 0.11.0 kept is still sent with once the owner upgrades and holds
    /// the table again, and its row removed after, as 0.11.0's writers are called, it's sent with no more.
    /// </summary>
    [Fact]
    public async Task A_grant_kept_on_0_11_0_is_still_sent_once_upgraded_and_retired_with_its_row_after()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.11.0");
        var owner = await InstalledAsync("granted",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, $"""
            create table oauth_retiring (id uuid primary key, tenant text not null, grant_id uuid, note text);
            {LeveeSchema.Isolation("oauth_retiring", "tenant")}
            grant select, insert, update, delete on oauth_retiring to app;
            """);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        var (tenant, id, grant) = ($"t{Guid.CreateVersion7():N}", Guid.CreateVersion7(), Guid.CreateVersion7());
        var row = $"'{tenant}', 'acme_files', 'public', 'oauth_retiring', '{id}', '{grant}'";
        var send = $"select d.verdict::text from levee_oauth_grant_decide({row}, 'send', null, null, null, null, null, null, null, interval '1 minute', interval '1 minute') d";
        await AppAsync(app, tenant, $"insert into oauth_retiring (id, tenant, grant_id) values ('{id}', '{tenant}', '{grant}')");
        var turn = await AppAsync(app, tenant, $"select c.turn from levee_oauth_consent_begin({row}, sha256('code'::bytea)) c");
        await AppAsync(app, tenant, $"select levee_oauth_consent_end({row}, {turn}, 'access'::bytea, interval '1 hour', 'refresh'::bytea)");
        Assert.Equal("send", await AppAsync(app, tenant, send));

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Grants);
        // As the app's new migration does: HoldAggregates from its model.
        using (var db = new RetiringDb(new DbContextOptionsBuilder<RetiringDb>().UseNpgsql().Options))
        {
            await OwnerAsync(owner, LeveeSchema.HoldAggregates(db.Model));
        }

        Assert.Equal("send", await AppAsync(app, tenant, send));
        await AppAsync(app, tenant, $"delete from oauth_retiring where id = '{id}'");
        Assert.Equal("required", await AppAsync(app, tenant, send));
    }

    /// <summary>
    /// 0.12.0 lets the platform administer a parent's membership by naming it, through the bodies a member's calls at its level
    /// now share: what 0.11.0's member calls wrote is the platform's to read once upgraded, a first owner the platform invites
    /// joins through 0.11.0's acceptance, 0.11.0's grant still changes what the platform lists, and 0.11.0's grants rerun take
    /// the platform's calls back until this release's run again.
    /// </summary>
    [Fact]
    public async Task A_parents_membership_from_0_11_0_is_the_platforms_to_administer_once_upgraded_and_its_member_calls_still_change_it()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.11.0");
        var grants = await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct);
        var owner = await InstalledAsync("parents", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct), grants);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        const string Ada = "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'ada', true), levee_parent_membership_pin('acme')";
        const string Platform = "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)";
        await OwnerAsync(owner, "insert into levee_parent_membership (parent, subject, role) values ('acme', 'ada', 'owner')");
        await AppStepsAsync(app, Ada, "select levee_parent_membership_grant('bo', 'reader', 'owner')");

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, LeveeSchema.Upgrade());

        // The upgrade's own grants reach the platform's calls before anyone reruns the runtime role's.
        Assert.Equal("ada:owner,bo:reader", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || role, ',' order by subject) from levee_parent_membership_admin_list('acme')"));
        await AppStepsAsync(app, Platform,
            "select o_id::text from levee_parent_invitation_admin_invite('globex', gen_random_uuid(), 'gia@example.test', 'gia@example.test', 'owner', now() + interval '1 day')");
        Assert.Equal("owner", await AppStepsAsync(app,
            "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'gia', true), set_config('levee.joining', 'invited', true)",
            "select o_role from levee_parent_invitation_accept('globex', array['gia@example.test'], array['owner', 'reader'], 'owner')"));
        await AppStepsAsync(app, Ada, "select levee_parent_membership_grant('cy', 'reader', 'owner')");
        Assert.Equal("ada:owner,bo:reader,cy:reader", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || role, ',' order by subject) from levee_parent_membership_admin_list('acme')"));
        Assert.Equal("gia:owner", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || role, ',' order by subject) from levee_parent_membership_admin_list('globex')"));

        await OwnerAsync(owner, grants);
        Assert.Equal(false, await AppStepsAsync(app, Platform,
            $"select has_function_privilege('{LeveeSchema.ParentAdminFunctions("public")[0]}', 'execute')"));
        await OwnerAsync(owner, PostgresFixture.Grants);
        Assert.Equal(true, await AppStepsAsync(app, Platform,
            $"select bool_and(has_function_privilege(f, 'execute')) from unnest(array['{string.Join("', '", LeveeSchema.ParentAdminFunctions("public"))}']) f"));
    }

    /// <summary>Runs <paramref name="settings"/>, then <paramref name="sql"/>, in one transaction of the runtime role, answering the last.</summary>
    private static async Task<object?> AppStepsAsync(string app, string settings, string sql)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand(settings, connection, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        var answer = await command.ExecuteScalarAsync(Ct);
        await tx.CommitAsync(Ct);
        return answer;
    }

    private static async Task<object?> AppAsync(string app, string scope, string sql)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true)", connection, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        var answer = await command.ExecuteScalarAsync(Ct);
        await tx.CommitAsync(Ct);
        return answer;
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
