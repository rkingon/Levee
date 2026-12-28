using Levee.EntityFrameworkCore;
using Levee.Identity;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// An installation from before sign-in was a module of its own, its platform's staff granted by address (taken by the person
    /// who signed in with it) and by domain (linked to one): as core's upgrade, the module's install and the grants find it.
    /// </summary>
    private async Task<(string Owner, string App, Guid Address, Guid Domain)> StaffedAsync(string release)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var owner = await InstalledAsync("staffed", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var (address, domain) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await OwnerAsync(owner, $"""
            insert into levee_staff (id, address, domain, subject, granted_by) values
              ('{address}', 'ADA@CORP.TEST', null, 'ada', 'platform-admin'),
              ('{domain}', null, 'TEAM.CORP.TEST', null, 'platform-admin'),
              (gen_random_uuid(), 'OLD@CORP.TEST', null, null, 'platform-admin');
            update levee_staff set revoked_at = now() where address = 'OLD@CORP.TEST';
            insert into levee_staff_link (staff, subject) values ('{domain}', 'bo');
            """);
        return (owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString, address, domain);
    }

    private const string Staffed = """
        select string_agg(coalesce(s.address, s.domain) || ':' || coalesce(s.subject, '') || ':' || (s.revoked_at is null)::text, ',' order by coalesce(s.address, s.domain))
          || '|' || (select string_agg(subject, ',') from levee_staff_link) from levee_staff s
        """;

    // Levee's staff unit, as sign-in's Host side opens it: the platform's, as the system subject that matches staff.
    private const string StaffUnit = "select set_config('levee.platform', 'on', true), set_config('levee.system', 'on', true), set_config('levee.subject', 'levee.staff', true)";

    [Fact]
    public async Task Staff_from_before_the_module_are_kept_and_matched_once_it_installs_and_the_grants_run()
    {
        var (owner, app, address, domain) = await StaffedAsync("0.14.0");
        var before = await OwnerScalarAsync(owner, Staffed);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(before, await OwnerScalarAsync(owner, Staffed));
        Assert.Equal(IdentityModuleSchema.Version, await OwnerScalarAsync(owner, $"select version from levee_module where name = '{IdentityModuleSchema.Name}'"));
        Assert.Equal(true, await AppStepsAsync(app, StaffUnit, $"select levee_staff_live('{address}', 'ada')"));
        Assert.Equal(true, await AppStepsAsync(app, StaffUnit, $"select levee_staff_live('{domain}', 'bo')"));
        Assert.Equal(domain, await AppStepsAsync(app, StaffUnit, "select levee_staff_match('cy', array['CY@TEAM.CORP.TEST'])"));
        // The approvals of 0.18.0 installed beside them, the runtime role's to ask through Levee's staff unit.
        Assert.Equal(0, await AppStepsAsync(app, StaffUnit, "select count(*)::int from levee_staff_approval_pending('ada')"));
    }

    /// <summary>
    /// An app that upgrades from before the module without composing it keeps every grant (Levee drops nothing of a feature it
    /// doesn't compose), and its role is granted none of their functions.
    /// </summary>
    [Fact]
    public async Task Staff_an_app_upgrades_without_composing_are_kept_and_reached_by_none_of_its_roles()
    {
        var (owner, app, _, _) = await StaffedAsync("0.14.0");
        var before = await OwnerScalarAsync(owner, Staffed);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Grants);

        Assert.Equal(before, await OwnerScalarAsync(owner, Staffed));
        Assert.Equal(false, await AppStepsAsync(app, "select 1",
            $"select bool_or(has_function_privilege(to_regprocedure(f), 'execute')) from unnest(array['{string.Join("', '", IdentityModuleSchema.StaffFunctions("public"))}']) f"));
    }

    /// <summary>
    /// A 0.18.0 Host's calls of the approvals it knows, on a schema 0.18.1 installed: its entry points are there, the runtime
    /// role's, and answer as they did (0.18.1's own are new ones beside them).
    /// </summary>
    [Fact]
    public async Task A_0_18_0_Hosts_approval_calls_answer_as_before_on_the_schema_0_18_1_installs()
    {
        var (owner, app, address, _) = await StaffedAsync("0.14.0");
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        const string Call = "'ada', null::text, null::text, null::uuid, 'ops.forget', 'platform', 'h', '{}'::jsonb";
        const string Ada = "select set_config('levee.subject', 'ada', true)";

        var asked = await AppStepsAsync(app, StaffUnit, $"select levee_staff_approval_ask(gen_random_uuid(), {Call})");
        var again = await AppStepsAsync(app, StaffUnit, $"select levee_staff_approval_ask(gen_random_uuid(), {Call})");
        var approved = await AppStepsAsync(app, StaffUnit, $"select levee_staff_approval_approve('{asked}', 'ada')");
        var held = await AppStepsAsync(app, Ada, $"select levee_staff_hold('{address}', 'ada')");
        var spent = await AppStepsAsync(app, Ada, $"select levee_staff_approval_spend({Call})");
        var spentAgain = await AppStepsAsync(app, Ada, $"select levee_staff_approval_spend({Call})");

        Assert.IsType<Guid>(asked);
        Assert.Equal(asked, again);
        Assert.Equal(true, approved);
        Assert.Equal(true, held);
        Assert.Equal(true, spent);
        Assert.Equal(false, spentAgain);
    }
}
