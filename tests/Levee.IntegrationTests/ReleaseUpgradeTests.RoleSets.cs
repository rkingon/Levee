using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// 0.25.0 holds a set of roles a member and an invitation, the declared ones by name in a column of their own: what 0.24.2
/// kept, its members and pending invitations at a partition and at a parent, is each one's one-role set once upgraded, a role
/// named like an id included, and the runtime role reaches it through the set calls alone.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    /// <summary>A declared role whose name is spelled as an id is: still the app's declared role, never anything else's.</summary>
    private const string Spelled = "4f2a9c1e-7b3d-4e8a-9f60-2c1d5e7a8b90";

    private const string InAcme = "select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.subject', 'ada', true)";

    private const string AsPlatform = "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)";

    private static string Joining(string subject, string? scope = null) =>
        $"select set_config('levee.membered', 'on', true), set_config('levee.subject', '{subject}', true), set_config('levee.joining', 'invited', true)"
        + (scope is null ? "" : $", set_config('levee.scope', '{scope}', true)");

    /// <summary>0.24.2's schema, Levee.Invitations' version 5 and their grants, as its CLI printed them and its Tool installed them.</summary>
    private async Task<string> Installed0242Async(string kind)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.24.2");
        return await InstalledAsync(kind, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "modules.sql"), Ct) + "\n" + await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
    }

    /// <summary>What 0.24.2's runtime role made through its scalar calls: a partition's members and a parent's, and an invitation pending to each.</summary>
    private static async Task KeptBy0242Async(string owner, string app)
    {
        await OwnerAsync(owner, """
            insert into levee_membership (partition, subject, role) values ('acme', 'ada', 'owner');
            insert into levee_parent_membership (parent, subject, role) values ('globex', 'gus', 'owner'), ('umbrella', 'una', 'owner');
            """);
        await AppStepsAsync(app, InAcme, $"select levee_membership_grant('bo', '{Spelled}', 'owner')");
        await AppStepsAsync(app, InAcme, $"select o_id::text from levee_invitation_invite(gen_random_uuid(), 'Gia@Example.test', 'gia@example.test', '{Spelled}', now() + interval '7 days')");
        await AppStepsAsync(app, AsPlatform, "select levee_parent_membership_admin_grant('globex', 'hal', 'reader', 'owner')");
        foreach (var parent in new[] { "globex", "umbrella" })
        {
            await AppStepsAsync(app, AsPlatform,
                $"select o_id::text from levee_parent_invitation_admin_invite('{parent}', gen_random_uuid(), 'ivy@example.test', 'ivy@example.test', 'owner', now() + interval '7 days')");
        }
    }

    [Fact]
    public async Task What_0_24_2_kept_is_each_ones_set_of_its_one_role_once_upgraded_twice_and_the_runtime_role_reaches_it_through_the_set_calls()
    {
        var owner = await Installed0242Async("rolesets");
        var app = AppOf(owner);
        await KeptBy0242Async(owner, app);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        // A rerun of the upgrade and the modules, with no grants after, keeps each function as it is, and what it's granted.
        const string Kept = """
            select string_agg(p.oid::regprocedure::text || ':' || p.oid || ':' || has_function_privilege('app', p.oid, 'execute'), ',' order by p.oid::regprocedure::text)
              from pg_proc p where p.pronamespace = 'public'::regnamespace and (p.proname like 'levee_%membership%' or p.proname like 'levee_%invitation%' or p.proname like 'levee_tenant_role%')
            """;
        var granted = await OwnerScalarAsync(owner, Kept);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules);
        Assert.Equal(granted, await OwnerScalarAsync(owner, Kept));

        Assert.Equal($"ada:owner,bo:{Spelled}", await AppStepsAsync(app, InAcme,
            "select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject) from levee_membership_list()"));
        Assert.Equal("gus:owner,hal:reader", await AppStepsAsync(app, AsPlatform,
            "select string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject) from levee_parent_membership_admin_list('globex')"));
        Assert.Equal(Spelled, await AppStepsAsync(app,
            "select set_config('levee.scope', 'acme', true), set_config('levee.membered', 'on', true), set_config('levee.subject', 'bo', true)",
            "select array_to_string(o_roles, ',') from levee_membership_pin_inherited()"));
        // Every row kept holds no tenant's role, and the upgraded schema defines, grants and pins one.
        Assert.Equal(0L, await OwnerScalarAsync(owner, """
            select (select count(*) from levee_membership where tenant_roles <> '{}') + (select count(*) from levee_parent_membership where tenant_roles <> '{}')
              + (select count(*) from levee_invitation where tenant_roles <> '{}') + (select count(*) from levee_parent_invitation where tenant_roles <> '{}')
            """));
        var role = Guid.CreateVersion7();
        Assert.Equal("", await AppStepsAsync(app, InAcme, $"select coalesce(levee_tenant_role_define('{role}', 'Dispatcher', array['leads.read']), '')"));
        await AppStepsAsync(app, InAcme, $"select levee_membership_grant('bo', array['{Spelled}'], array['{role}']::uuid[], 'owner')");
        Assert.Equal($"{role}:leads.read", await AppStepsAsync(app,
            "select set_config('levee.scope', 'acme', true), set_config('levee.membered', 'on', true), set_config('levee.subject', 'bo', true)",
            "select array_to_string(o_tenant_roles, ',') || ':' || array_to_string(o_tenant_access, ',') from levee_membership_pin_inherited()"));
        Assert.Equal(Spelled, await AppStepsAsync(app, Joining("gia", "acme"),
            "select array_to_string(o_roles, ',') from levee_invitation_accept(array['gia@example.test'], array['owner', 'reader', '" + Spelled + "'], 'owner')"));
        Assert.Equal("owner", await AppStepsAsync(app, Joining("ivy"),
            "select array_to_string(o_roles, ',') from levee_parent_invitation_accept('globex', array['ivy@example.test'], array['owner', 'reader'], 'owner')"));
        Assert.Equal("accepted,accepted,pending", await OwnerScalarAsync(owner,
            "select string_agg(state, ',' order by state) from (select state from levee_invitation union all select state from levee_parent_invitation) i"));
        Assert.Equal(true, await OwnerScalarAsync(owner, """
            select to_regprocedure('levee_membership_grant(text, text, text)') is null and to_regprocedure('levee_membership_pin()') is null
              and to_regprocedure('levee_parent_membership_admin_grant(text, text, text, text)') is null
              and to_regprocedure('levee_invitation_invite(uuid, text, text, text, timestamptz)') is null
              and has_function_privilege('app', 'levee_membership_grant(text, text[], uuid[], text)', 'execute')
              and has_function_privilege('app', 'levee_parent_membership_admin_grant(text, text, text[], uuid[], text)', 'execute')
              and has_function_privilege('app', 'levee_invitation_invite(uuid, text, text, text[], uuid[], timestamptz)', 'execute')
              and not has_function_privilege('app', 'levee_roles(text[], uuid[])', 'execute')
            """));
    }

    /// <summary>
    /// An upgrade whose Tool composes no invitations leaves Levee.Invitations' version 5 as it was: its pending invitations kept,
    /// the sweep and a parent's ending still running through it, and a later install of version 6 accepting them into their sets.
    /// </summary>
    [Fact]
    public async Task Invitations_an_upgrade_left_at_version_5_are_kept_swept_and_ended_and_accepted_once_version_6_installs()
    {
        var owner = await Installed0242Async("rolesets_v5");
        var app = AppOf(owner);
        await KeptBy0242Async(owner, app);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Grants);

        Assert.Equal(5, await OwnerScalarAsync(owner, "select version from levee_module where name = 'invitations'"));
        Assert.Equal(0, await OwnerScalarAsync(owner, "select levee_invitation_sweep()"));
        Assert.Equal(DBNull.Value, await AppStepsAsync(app, AsPlatform, "select o_refused from levee_parent_end('umbrella', 'owner')"));
        Assert.Equal("pending,pending,revoked", await OwnerScalarAsync(owner,
            "select string_agg(state, ',' order by state) from (select state from levee_invitation union all select state from levee_parent_invitation) i"));

        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(Spelled, await AppStepsAsync(app, Joining("gia", "acme"),
            "select array_to_string(o_roles, ',') from levee_invitation_accept(array['gia@example.test'], array['owner', '" + Spelled + "'], 'owner')"));
        Assert.Equal("owner", await AppStepsAsync(app, Joining("ivy"),
            "select array_to_string(o_roles, ',') from levee_parent_invitation_accept('globex', array['ivy@example.test'], array['owner', 'reader'], 'owner')"));
    }

    /// <summary>
    /// A 0.24.2 installation its upgrade didn't reach is refused by the deploy's grants, and the Host's start names the same fix,
    /// read as the runtime role; once upgraded, it starts.
    /// </summary>
    [Fact]
    public async Task A_0_24_2_installation_its_upgrade_didnt_reach_is_refused_by_the_grants_and_the_start_until_it_runs()
    {
        var owner = await Installed0242Async("rolesets_guard");
        var refusal = PostgresChecks.RoleSetsNotInstalled.Format("public", "");
        await OwnerAsync(owner, PostgresFixture.OxbowUpgrade);

        var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants));
        Assert.Equal(refusal, tool.MessageText);
        Assert.Contains(refusal, await StartProblemsAsync(AppOf(owner)));
        Assert.Contains("migrationBuilder.UpgradeLeveeSchema()", refusal, StringComparison.Ordinal);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Empty(await StartProblemsAsync(AppOf(owner)));
    }

    /// <summary>The same probe in a schema of the app's, as the runtime role, the Fix naming that schema.</summary>
    [Fact]
    public async Task A_named_schema_holding_one_role_a_member_is_refused_with_its_own_fix()
    {
        var name = $"release_rolesets_named_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, "create schema guard_named;\n" + LeveeSchema.Create("guard_named") + LeveeSchema.Grants("app", "guard_named"));
        var app = AppOf(owner);
        var refusal = PostgresChecks.RoleSetsNotInstalled.Format("guard_named", "\"guard_named\"");

        await OwnerAsync(owner, "alter table guard_named.levee_membership add column role text;");
        Assert.Contains(refusal, await NamedProblemsAsync(app));
        var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.Grants("app", "guard_named")));
        Assert.Equal(refusal, tool.MessageText);

        await OwnerAsync(owner, "alter table guard_named.levee_membership drop column role;");
        Assert.DoesNotContain(refusal, await NamedProblemsAsync(app));
    }
}
