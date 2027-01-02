using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A release's installation as its own CLI printed it (<c>Upgrades/&lt;release&gt;</c>), brought up to date as the changelog
/// says, is the one this release installs: every table, column, constraint, index, policy, trigger, function and grant
/// Levee and Oxbow keep, alike. A release adds its predecessor's snapshot here.
/// </summary>
public sealed partial class ReleaseUpgradeTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.9.1")]
    [InlineData("0.10.0")]
    [InlineData("0.11.0")]
    [InlineData("0.12.0")]
    [InlineData("0.12.1")]
    [InlineData("0.12.2")]
    [InlineData("0.13.0")]
    [InlineData("0.13.1")]
    [InlineData("0.14.0")]
    [InlineData("0.15.0")]
    [InlineData("0.16.0")]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    [InlineData("0.17.2")]
    [InlineData("0.18.0")]
    [InlineData("0.18.1")]
    [InlineData("0.18.2")]
    [InlineData("0.19.0")]
    [InlineData("0.19.1")]
    [InlineData("0.20.0")]
    [InlineData("0.20.1")]
    [InlineData("0.21.0")]
    [InlineData("0.22.0")]
    [InlineData("0.23.0")]
    [InlineData("0.24.0")]
    [InlineData("0.24.1")]
    [InlineData("0.24.2")]
    [InlineData("0.25.0")]
    [InlineData("0.26.0")]
    [InlineData("0.27.0")]
    [InlineData("0.28.0")]
    [InlineData("0.29.0")]
    [InlineData("0.30.0")]
    [InlineData("0.31.0")]
    [InlineData("0.32.0")]
    [InlineData("0.32.1")]
    [InlineData("0.32.2")]
    [InlineData("0.33.0")]
    [InlineData("0.33.1")]
    [InlineData("0.34.0")]
    [InlineData("0.35.0")]
    [InlineData("0.35.1")]
    public async Task An_installation_of_the_release_before_upgraded_twice_and_granted_is_what_this_release_installs(string release)
    {
        // Composing Levee's invitations and API access, as every release before had them, so their tables and functions are on both
        // sides; installed between the upgrades too, as a deploy runs the Tool's modules after each.
        var fresh = await InstalledAsync("fresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var upgraded = await InstalledAsync("upgraded",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        // As the Tool runs them: the migrations (Levee's schema), Oxbow's (LeveeJobsSchema.Create), then the modules and the grants.
        await OwnerAsync(upgraded, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(upgraded, OxbowSql.Create("public"));
        await OwnerAsync(upgraded, PostgresFixture.Modules);
        await OwnerAsync(upgraded, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(upgraded, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        var made = await CatalogAsync(fresh);
        var brought = await CatalogAsync(upgraded);

        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }

    /// <summary>
    /// 0.12.2 keeps Levee's scope functions from PUBLIC, where a login granted an isolated table and not them could set the
    /// scope to every tenant's: an installation of 0.12.1 is closed by the owner's upgrade alone, and by the grants alone (an
    /// app's migration made its schema once, and never upgrades it), and its app reads its own scope's rows as before.
    /// </summary>
    [Theory]
    [InlineData("upgrade")]
    [InlineData("grants")]
    public async Task A_0_12_1_installation_refuses_a_login_not_levees_its_isolated_rows_once_upgraded_or_granted_again(string by)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.12.1");
        var owner = await InstalledAsync("reader",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var reader = $"reader_{Guid.CreateVersion7():N}"[..30];
        await OwnerAsync(owner, $"""
            begin;
            select set_config('levee.platform', 'on', true);
            insert into notes values (gen_random_uuid(), 'acme', 'kept', now()), (gen_random_uuid(), 'globex', 'kept', now());
            commit;
            create role {reader} login password 'reader' nosuperuser nobypassrls nocreaterole nocreatedb;
            grant usage on schema public to {reader};
            grant select on notes to {reader};
            """);
        var login = new NpgsqlConnectionStringBuilder(owner) { Username = reader, Password = "reader" }.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;

        Assert.Equal(2, await NotesAsync(login, "on"));

        await OwnerAsync(owner, by == "upgrade" ? PostgresFixture.Upgraded() : PostgresFixture.OxbowUpgrade + "\n" + PostgresFixture.Grants);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => NotesAsync(login, "on"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var privileges = new NpgsqlCommand($"""
                select has_function_privilege('{reader}', 'public.levee_scope()', 'execute') or has_function_privilege('{reader}', 'public.levee_platform()', 'execute')
                """, connection);
            Assert.Equal(false, await privileges.ExecuteScalarAsync(Ct));
        }
        Assert.Equal(1, await NotesAsync(app, "off"));
    }

    private static async Task<long> NotesAsync(string login, string platform)
    {
        await using var connection = new NpgsqlConnection(login);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var read = new NpgsqlCommand(
            $"select set_config('levee.scope', 'acme', true), set_config('levee.platform', '{platform}', true); select count(*) from notes;", connection, tx);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        return reader.GetInt64(0);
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
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => sink,
            d => d.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = database }.ConnectionString)));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await drains.RunAsync(name, Ct);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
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
        // Isolated as 0.11.0's installer isolated it, which its upgrade moves to the key compared exactly.
        await OwnerAsync(owner, """
            create table oauth_retiring (id uuid primary key, tenant text not null, grant_id uuid, note text);
            alter table oauth_retiring enable row level security;
            alter table oauth_retiring force row level security;
            create policy levee_scope on oauth_retiring using (levee_platform() or tenant = nullif(levee_scope(), '')::text)
              with check (levee_platform() or tenant = nullif(levee_scope(), '')::text);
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

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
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
    /// joins through 0.11.0's acceptance, 0.11.0's grant still changes what the platform lists, and 0.11.0's grants, which name
    /// calls 0.25.0 took away, fail whole when they're run again, leaving this release's.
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

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);

        // The upgrade's own grants reach the platform's calls before anyone reruns the runtime role's.
        Assert.Equal("ada:owner,bo:reader", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject) from levee_parent_membership_admin_list('acme')"));
        // A parent's invitations, named by the platform, are Levee.Invitations': installed, and granted, as the Tool does both.
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await AppStepsAsync(app, Platform,
            "select o_id::text from levee_parent_invitation_admin_invite('globex', gen_random_uuid(), 'gia@example.test', 'gia@example.test', array['owner'], array[]::uuid[], now() + interval '1 day')");
        Assert.Equal("owner", await AppStepsAsync(app,
            "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'gia', true), set_config('levee.joining', 'invited', true)",
            "select array_to_string(o_roles, ',') from levee_parent_invitation_accept('globex', array['gia@example.test'], array['owner', 'reader'], 'owner')"));
        await AppStepsAsync(app, Ada, "select levee_parent_membership_grant('cy', array['reader'], array[]::uuid[], 'owner')");
        Assert.Equal("ada:owner,bo:reader,cy:reader", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject) from levee_parent_membership_admin_list('acme')"));
        Assert.Equal("gia:owner", await AppStepsAsync(app, Platform,
            "select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject) from levee_parent_membership_admin_list('globex')"));

        // 0.11.0's grants name the scalar calls 0.25.0 took away: run again, they fail whole and take back nothing.
        await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, grants));
        Assert.Equal(true, await AppStepsAsync(app, Platform,
            $"select bool_and(has_function_privilege(f, 'execute')) from unnest(array['{string.Join("', '", [.. LeveeSchema.ParentAdminFunctions("public"),
                .. Levee.Invitations.InvitationsSchema.NamedParent("public")])}']) f"));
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

    /// <summary>
    /// 0.12.0 told a client's hand-over from its first token, and bound a client to a parent: a client 0.11.0 registered is let in
    /// as it was issued, still found by a Host from before and by this release's readers alike, as the runtime role, and an upgrade
    /// run again lets in no client still awaiting its hand-over.
    /// </summary>
    [Fact]
    public async Task A_client_registered_on_0_11_0_is_let_in_once_upgraded_and_a_rerun_lets_in_no_held_one()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.11.0");
        var owner = await InstalledAsync("clients",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var (old, held) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await OwnerAsync(owner, $"""
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by, issued_at, activated_at)
              values ('{old}', 'lvs_aaaaaaaaaaaaaaaa', sha256('s'::bytea), 'acme:live', array['integration'], 'ada', now() - interval '1 day', now());
            """);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        await OwnerAsync(owner, $"""
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by, handed_over_at)
              values ('{held}', 'lvs_bbbbbbbbbbbbbbbb', sha256('s'::bytea), 'acme:live', array['integration'], 'ada', null);
            """);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        // The upgrade's own grants reach every client function the runtime role 0.11.0 granted runs, before its grants rerun.
        Assert.Equal(true, await AppStepsAsync(app, "select",
            $"select bool_and(has_function_privilege(f, 'execute')) from unnest(array['{string.Join("', '", LeveeSchema.ClientFunctions("public"))}']) f"));
        await OwnerAsync(owner, PostgresFixture.Grants);

        Assert.Equal(true, await OwnerScalarAsync(owner, $"select handed_over_at = issued_at from levee_registered_client where id = '{old}'"));
        Assert.Equal(true, await OwnerScalarAsync(owner, $"select handed_over_at is null from levee_registered_client where id = '{held}'"));
        const string Unit = "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', 'levee.clients', true)";
        Assert.Equal(1L, await AppStepsAsync(app, Unit, "select count(*) from levee_registered_client_resolve('lvs_aaaaaaaaaaaaaaaa')"));
        Assert.Equal(true, await AppStepsAsync(app, Unit, "select handed_over from levee_registered_client_find('lvs_aaaaaaaaaaaaaaaa')"));
        Assert.Equal(0L, await AppStepsAsync(app, Unit, "select count(*) from levee_registered_client_resolve('lvs_bbbbbbbbbbbbbbbb')"));
    }

    /// <summary>
    /// 0.15.0 names a registered client's subject by whether the owner adopted it, and registers one only under the app's lead: a
    /// 0.14.0 installation is granted before its upgrade, keeps each client's subject once upgraded, takes the app's leads, which a
    /// rerun of the upgrade keeps, and its role registers a client under them alone.
    /// </summary>
    [Fact]
    public async Task A_0_14_0_installation_keeps_each_clients_subject_once_upgraded_and_takes_the_apps_leads_which_a_rerun_keeps()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("leads",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        // This release's grants, before the owner's upgrade, after Oxbow's.
        await OwnerAsync(owner, PostgresFixture.OxbowUpgrade + "\n" + PostgresFixture.Grants);
        await OwnerAsync(owner, """
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'lvs_aaaaaaaaaaaaaaaa', sha256('s'::bytea), 'acme:live', array['integration'], 'ada'),
                     (gen_random_uuid(), 'portal-sync', sha256('s'::bytea), 'acme:live', array['integration'], 'levee.owner');
            """);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        await OwnerAsync(owner, PostgresFixture.Grants);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        const string Unit = "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', 'levee.clients', true)";
        Assert.Equal(false, await AppStepsAsync(app, Unit, "select adopted from levee_registered_client_find('lvs_aaaaaaaaaaaaaaaa')"));
        Assert.Equal(true, await AppStepsAsync(app, Unit, "select adopted from levee_registered_client_take('portal-sync')"));
        Assert.Equal(0L, await AppStepsAsync(app, "select", "select count(*) from levee_credential_leads()"));

        // Its leads, keeping the one its client was made under; one that drops it is refused.
        var leads = new CredentialLeads { RegisteredClients = new("acme_", "lvs_"), ApiKeys = new("acmek_") };
        var dropped = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_") })));
        Assert.Contains("lvs_aaaaaaaaaaaaaaaa", dropped.MessageText, StringComparison.Ordinal);
        await OwnerAsync(owner, LeveeSchema.CredentialLeads(leads));
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        Assert.Equal("api_key:acmek_:True registered_client:acme_:True registered_client:lvs_:False",
            await AppStepsAsync(app, "select", "select string_agg(kind || ':' || lead || ':' || case when issued then 'True' else 'False' end, ' ' order by kind, lead) from levee_credential_leads()"));

        const string Write = "select set_config('levee.scope', 'acme:live', true), set_config('levee.subject', 'ada', true)";
        Assert.Equal(1, await AppStepsAsync(app, Write,
            "select 1 from levee_registered_client_issue(gen_random_uuid(), 'acme_bbbbbbbbbbbbbbbb', sha256('x'::bytea), array['integration'], true)"));
        foreach (var refused in new[] { "lvs_cccccccccccccccc", "acme_short", "other_dddddddddddddddd" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => AppStepsAsync(app, Write,
                $"select 1 from levee_registered_client_issue(gen_random_uuid(), '{refused}', sha256('x'::bytea), array['integration'], true)"));
            Assert.Equal("22023", error.SqlState);
        }
    }

    /// <summary>
    /// A 0.14.0 installation holds the clients and keys its Hosts issued under Levee's own leads, lvs_ and lvk_, and its upgrade
    /// lists no lead: a Host doesn't start on it, whatever it reads, naming each lead and the owner's write that keeps it; once the
    /// owner writes them (docs/deploying.md, From 0.14 to 0.15), a Host declaring the same starts, and a key 0.14.0 issued
    /// authenticates as it was presented, under its own lead alone.
    /// </summary>
    [Fact]
    public async Task A_populated_0_14_0_installation_starts_no_Host_until_the_owner_keeps_its_leads_and_its_keys_authenticate_as_issued()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("issued",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        // As 0.14.0's Hosts issued them: a client's id lvs_<public id>, a key lvk_<public id>_<secret> with the secret's hash kept.
        await OwnerAsync(owner, """
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'lvs_aaaaaaaaaaaaaaaa', sha256('s'::bytea), 'acme:live', array['integration'], 'ada');
            insert into levee_api_key (id, prefix, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'bbbbbbbbbbbbbbbb', sha256('the-secret'::bytea), 'acme:live', array['integration'], 'ada');
            """);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        Assert.Equal("lvk_", await OwnerScalarAsync(owner, "select lead from levee_api_key"));

        // A Host that neither reads keys nor registers clients, and declares no lead: the empty table is its leads, and still it's refused.
        using (var bare = LeadsHost(app, null))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => bare.StartAsync(Ct));
            Assert.Contains(PostgresChecks.CredentialLeadsUnlisted.Format("public", "API keys under 'lvk_', registered clients under 'lvs_'",
                "new CredentialLeads { RegisteredClients = new(\"<your-lead>_\", \"lvs_\"), ApiKeys = new(\"<your-lead>k_\", \"lvk_\") }"), refused.Message, StringComparison.Ordinal);
        }
        // One declaring the app's own: the one Fix keeps them, and no other problem about the leads beside it.
        var leads = new CredentialLeads { RegisteredClients = new("acme_", "lvs_"), ApiKeys = new("acmek_", "lvk_") };
        using (var declared = LeadsHost(app, new CredentialLeads { RegisteredClients = new("acme_"), ApiKeys = new("acmek_") }))
        {
            var refused = (await Assert.ThrowsAsync<InvalidOperationException>(() => declared.StartAsync(Ct))).Message;
            Assert.Contains($"migrationBuilder.Sql(LeveeSchema.CredentialLeads({leads.Declared()}, \"public\"))", refused, StringComparison.Ordinal);
            Assert.DoesNotContain("The Host declares the credential leads", refused, StringComparison.Ordinal);
        }

        await OwnerAsync(owner, LeveeSchema.CredentialLeads(leads));
        using var host = LeadsHost(app, leads);
        await host.StartAsync(Ct);
        try
        {
            async Task<AuthenticateResult> PresentedAsync(string key)
            {
                await using var scope = host.Services.CreateAsyncScope();
                var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                http.Request.Headers.Authorization = $"Bearer {key}";
                return await http.AuthenticateAsync(LeveeApiKeys.Scheme);
            }
            var issued = await PresentedAsync("lvk_bbbbbbbbbbbbbbbb_the-secret");
            Assert.True(issued.Succeeded, issued.Failure?.Message);
            Assert.Equal("bbbbbbbbbbbbbbbb", issued.Principal!.FindFirst(LeveeClaims.Subject)!.Value);
            // A key of the scope's own, as every key before 0.17.0 is: its caller holds no holder.
            Assert.Null(issued.Principal.FindFirst(LeveeClaims.Holder));
            Assert.False((await PresentedAsync("acmek_bbbbbbbbbbbbbbbb_the-secret")).Succeeded);
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    private static IHost LeadsHost(string app, CredentialLeads? leads)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            if (leads is not null)
            {
                o.CredentialLeads(leads);
            }
        });
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (leads?.ApiKeys is not null)
        {
            builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys();
        }
        return builder.Build();
    }

    private static async Task<object?> OwnerScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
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

    /// <summary>
    /// 0.12.0 counts a quota across a parent or the platform with a function its upgrade adds, and reads a partition's
    /// read-only rows when it founds one: a 0.11.0 installation with counts spent and rows kept doesn't start a Host counting
    /// across until the owner upgrades it, then counts as it counted, and a populated partition's table made read-only keeps its rows.
    /// </summary>
    [Fact]
    public async Task A_0_11_0_installation_counts_across_once_upgraded_and_keeps_what_it_counted_and_held()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.11.0");
        var owner = await InstalledAsync("across",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        // The hour's count is read in the same hour's window as it's kept in.
        await postgres.InOneQuotaWindowAsync(TimeSpan.FromHours(1));
        await OwnerAsync(owner, """
            insert into levee_quota (name, key, window_start, expires_at, count)
            select 'probe.kept', 'c:acme', w, w + interval '3600 seconds', 2
            from (select to_timestamp(floor(extract(epoch from clock_timestamp()) / 3600) * 3600) as w) s;
            create table kept_plans (id uuid primary key, tenant text not null);
            alter table kept_plans enable row level security;
            alter table kept_plans force row level security;
            create policy levee_scope on kept_plans using (levee_platform() or tenant = nullif(split_part(levee_scope(), ':', 1), '')::text)
              with check (levee_platform() or tenant = nullif(split_part(levee_scope(), ':', 1), '')::text);
            grant select, insert, update, delete on kept_plans to app;
            select set_config('levee.platform', 'on', false);
            insert into kept_plans values (gen_random_uuid(), 'acme');
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null);
        using var host = builder.Build();
        async Task<IReadOnlyList<string>> ProblemsAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await new IsolationAtStart<SampleDbContext>().ProblemsAsync(scope.ServiceProvider, Ct);
        }

        var before = await ProblemsAsync();
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(owner, LeveeSchema.PartitionReadOnly("kept_plans", "tenant") + PostgresFixture.Grants);
        var after = await ProblemsAsync();

        Assert.Contains(before, p => p.Contains("are counted across a parent or the platform", StringComparison.Ordinal));
        Assert.Empty(after);
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var read = new NpgsqlCommand("""
            select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true);
            select levee_quota_take('probe.kept', 'scope', 'ada', 2, 3600) is not null;
            select count(*) from kept_plans;
            select levee_quota_take_across('probe.everyone', 'platform', 1, 3600) is null;
            """, connection, tx);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        Assert.True(reader.GetBoolean(0));
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        Assert.Equal(1, reader.GetInt64(0));
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        Assert.True(reader.GetBoolean(0));
    }

    /// <summary>
    /// An installation of 0.14.0 with policies its installers wrote on populated tables of the app's
    /// (<c>Upgrades/0.14.0/isolation.sql</c>, its CLI's <c>db isolate</c>: the key cast to a type, an integer's to another
    /// integer, or compared under the column's collation, and one on a numeric column), beside a policy of the app's own and
    /// one under Levee's name that no installer wrote: the start refuses the schema until the owner upgrades it; the upgrade,
    /// run twice, moves each policy an installer wrote on a key's column, leaves the others as they were, and a read kept
    /// under an old policy is read again; then, the installer again where the start names it (the numeric column moved
    /// first), the app's role reads and writes each table by its key exactly as spelled.
    /// </summary>
    [Fact]
    public async Task Policies_0_14_0_wrote_compare_their_keys_exactly_once_the_owner_upgrades_and_a_read_kept_under_one_is_read_again()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("keys",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var isolations = Isolations(await File.ReadAllTextAsync(Path.Combine(upgrades, "isolation.sql"), Ct));
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        var org = Guid.Parse("0193c2a4-5e6f-7a8b-9c0d-1e2f3a4b5c6d");
        await OwnerAsync(owner, $"""
            create collation levee_test_caseless (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            drop policy levee_scope on notes;
            alter table notes alter column tenant type text collate levee_test_caseless;
            create table legacy_guids (id uuid primary key, tenant uuid not null);
            create table legacy_numbers (id uuid primary key, workspace integer not null);
            create table legacy_wide (id uuid primary key, workspace integer not null);
            create table legacy_plans (id uuid primary key, workspace varchar(8) not null);
            create table legacy_org_members (id uuid primary key, org uuid not null);
            create table legacy_amounts (id uuid primary key, account numeric not null);
            {string.Concat(isolations.Values)}
            -- 0.14.0's declared Guid, which only EnableDeclaredIsolation wrote: its uuid read as text.
            create table legacy_declared (id uuid primary key, tenant uuid not null);
            alter table legacy_declared enable row level security;
            alter table legacy_declared force row level security;
            create policy levee_scope on legacy_declared using (levee_platform() or tenant::text = nullif(levee_scope(), ''))
              with check (levee_platform() or tenant::text = nullif(levee_scope(), ''));
            create table legacy_projects (id text primary key, org uuid not null);
            {Bare.Of(LeveeSchema.Shared("legacy_projects"))}
            {LeveeSchema.ScopeParents("legacy_projects", "id", "org")}
            create table custom_rows (id uuid primary key, tenant text not null);
            alter table custom_rows enable row level security;
            alter table custom_rows force row level security;
            create policy custom_scope on custom_rows using (tenant = levee_scope()) with check (tenant = levee_scope());
            create table odd_rows (id uuid primary key, tenant text not null);
            alter table odd_rows enable row level security;
            alter table odd_rows force row level security;
            create policy levee_scope on odd_rows using (levee_platform() or tenant = nullif(levee_scope(), '') or tenant = 'everyone')
              with check (levee_platform() or tenant = nullif(levee_scope(), ''));
            -- No installer's: a uuid read as text against a partition's key, which only the whole scope's declared Guid was.
            create table partition_text_rows (id uuid primary key, tenant uuid not null);
            alter table partition_text_rows enable row level security;
            alter table partition_text_rows force row level security;
            create policy levee_scope on partition_text_rows using (levee_platform() or tenant::text = nullif(split_part(levee_scope(), ':', 1), ''))
              with check (levee_platform() or tenant::text = nullif(split_part(levee_scope(), ':', 1), ''));
            grant select, insert, update, delete on legacy_guids, legacy_numbers, legacy_wide, legacy_plans, legacy_declared, legacy_projects, legacy_org_members,
              legacy_amounts, custom_rows, odd_rows, partition_text_rows to app;
            select set_config('levee.platform', 'on', false);
            insert into notes values (gen_random_uuid(), 'acme', 'kept', now());
            insert into legacy_guids values (gen_random_uuid(), '{org}');
            insert into legacy_numbers values (gen_random_uuid(), 1);
            insert into legacy_wide values (gen_random_uuid(), 1);
            insert into legacy_plans values (gen_random_uuid(), 'acme');
            insert into legacy_declared values (gen_random_uuid(), '{org}');
            insert into legacy_projects values ('rocket', '{org}');
            insert into legacy_org_members values (gen_random_uuid(), '{org}');
            insert into legacy_amounts values (gen_random_uuid(), 7);
            insert into custom_rows values (gen_random_uuid(), 'acme');
            insert into odd_rows values (gen_random_uuid(), 'acme');
            insert into partition_text_rows values (gen_random_uuid(), '{org}');
            """);
        string Policy(string table, string name) =>
            $"select pg_get_expr(polqual, polrelid) || coalesce(' / ' || pg_get_expr(polwithcheck, polrelid), '') from pg_policy where polrelid = '{table}'::regclass and polname = '{name}'";
        var (custom, odd, partitionText, amounts) = (await OwnerScalarAsync(owner, Policy("custom_rows", "custom_scope")), await OwnerScalarAsync(owner, Policy("odd_rows", "levee_scope")),
            await OwnerScalarAsync(owner, Policy("partition_text_rows", "levee_scope")), await OwnerScalarAsync(owner, Policy("legacy_amounts", "levee_scope")));
        Assert.Equal(1L, await AppAsync(app, "ACME", "select count(*) from notes"));
        Assert.Equal(1L, await AppAsync(app, "01", "select count(*) from legacy_wide"));
        using var host = KeysHost(app);

        Assert.Contains(await KeysProblemsAsync(host), p => p.Contains("is from before 0.15.0", StringComparison.Ordinal));

        const string Generation = $"select coalesce(sum(writes), 0) from {LeveeSchema.ReadGenerationTable} where partition = ''";
        var before = await OwnerScalarAsync(owner, Generation);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        var moved = await OwnerScalarAsync(owner, Generation);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.NotEqual(before, moved);
        Assert.Equal(moved, await OwnerScalarAsync(owner, Generation));
        Assert.Equal((0L, 1L), (await AppAsync(app, "01", "select count(*) from legacy_wide"), await AppAsync(app, "1", "select count(*) from legacy_wide")));
        Assert.Equal(custom, await OwnerScalarAsync(owner, Policy("custom_rows", "custom_scope")));
        Assert.Equal(odd, await OwnerScalarAsync(owner, Policy("odd_rows", "levee_scope")));
        Assert.Equal(partitionText, await OwnerScalarAsync(owner, Policy("partition_text_rows", "levee_scope")));
        Assert.Equal(amounts, await OwnerScalarAsync(owner, Policy("legacy_amounts", "levee_scope")));
        var left = Assert.Single(await KeysProblemsAsync(host));
        Assert.Contains("odd_rows (levee_scope); partition_text_rows (levee_scope)", left, StringComparison.Ordinal);
        Assert.Contains("legacy_amounts.account numeric (levee_scope): drop policy if exists levee_scope on legacy_amounts; alter table legacy_amounts alter column "
            + "account type bigint using account::bigint where every value is a whole number in its range (else text, one spelling per owner); "
            + "migrationBuilder.EnableScopeIsolation(\"legacy_amounts\", \"account\")", left, StringComparison.Ordinal);

        // As the start's Fix says: the installer again takes the place of what it didn't write, the numeric column moved first;
        // again on a column the upgrade moved, it changes nothing.
        await OwnerAsync(owner, LeveeSchema.Isolation("odd_rows", "tenant") + LeveeSchema.PartitionIsolation("partition_text_rows", "tenant")
            + "drop policy if exists levee_scope on legacy_amounts; alter table legacy_amounts alter column account type bigint using account::bigint;"
            + LeveeSchema.Isolation("legacy_amounts", "account") + LeveeSchema.Isolation("legacy_wide", "workspace") + PostgresFixture.Grants);

        Assert.Empty(await KeysProblemsAsync(host));
        foreach (var (table, own, alias) in new[]
        {
            ("notes", "acme", "ACME"), ("legacy_guids", org.ToString(), org.ToString().ToUpperInvariant()), ("legacy_numbers", "1:live", "01:live"),
            ("legacy_wide", "1", "01"), ("legacy_plans", "acme:live", "ACME:live"), ("legacy_declared", org.ToString(), org.ToString("B")),
            ("legacy_org_members", "rocket", "ROCKET"), ("legacy_amounts", "7", "07"), ("odd_rows", "acme", "everyone"),
        })
        {
            Assert.Equal((table, 1L), (table, await AppAsync(app, own, $"select count(*) from {table}")));
            Assert.Equal((table, 0L), (table, await AppAsync(app, alias, $"select count(*) from {table}")));
        }
        await Assert.ThrowsAsync<PostgresException>(() => AppAsync(app, "01:live", "insert into legacy_numbers values (gen_random_uuid(), 1)"));
        Assert.Equal(1, await AppAsync(app, "1:live", "update legacy_numbers set workspace = 1 returning 1"));

        // A read kept under 0.14.0's policy put back by hand once the Host had checked the table, past the pipeline, so no
        // generation moves: the upgrade moves the policy and the generation with it, and the same caller's read is read again.
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.Equal(1, (await dispatcher.SendAsync(new CountNotes("acme"), new Member("ada@acme", "acme"), Ct)).Value);
        await OwnerAsync(owner, $"drop policy levee_scope on notes;\n{isolations["notes"]}");
        var aliased = new Member("zed@acme", "ACME");
        var read = await dispatcher.SendAsync(new CountNotes("ACME"), aliased, Ct);
        await OwnerAsync(owner, "select set_config('levee.platform', 'on', false); insert into notes values (gen_random_uuid(), 'acme', 'raw', now());");
        var kept = await dispatcher.SendAsync(new CountNotes("ACME"), aliased, Ct);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        var again = await dispatcher.SendAsync(new CountNotes("ACME"), aliased, Ct);

        Assert.Equal((1, 1, 0), (read.Value, kept.Value, again.Value));
    }

    /// <summary>Each table's isolation in <c>isolation.sql</c>, under the command that printed it.</summary>
    private static Dictionary<string, string> Isolations(string sql) =>
        sql.Split("-- dotnet levee db isolate ", StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(part => part[..part.IndexOf(' ', StringComparison.Ordinal)], part => part[part.IndexOf('\n', StringComparison.Ordinal)..], StringComparer.Ordinal);

    private static IHost KeysHost(string app)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static async Task<IReadOnlyList<string>> KeysProblemsAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<SampleDbContext>().ProblemsAsync(scope.ServiceProvider, Ct);
    }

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
