using Levee.EntityFrameworkCore;
using Levee.Invitations;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// An installation from before invitations were a module of their own, holding pending, accepted, revoked and long-ended
    /// invitations to a partition and to a parent: as core's upgrade, the module's install and the grants find it, composed or not.
    /// </summary>
    private async Task<(string Owner, string App)> InvitedAsync(string release)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var owner = await InstalledAsync("invited", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, """
            insert into levee_membership (partition, subject, role) values ('acme', 'ada', 'owner');
            insert into levee_parent_membership (parent, subject, role) values ('globex', 'gus', 'owner');
            insert into levee_invitation (id, partition, address, canonical, role, invited_by, expires_at, state, ended_at, ended_by) values
              (gen_random_uuid(), 'acme', 'Gia@Example.test', 'gia@example.test', 'reader', 'ada', now() + interval '7 days', 'pending', null, null),
              (gen_random_uuid(), 'acme', 'bo@example.test', 'bo@example.test', 'reader', 'ada', now() + interval '7 days', 'accepted', now(), 'bo'),
              (gen_random_uuid(), 'acme', 'cy@example.test', 'cy@example.test', 'reader', 'ada', now() + interval '7 days', 'revoked', now(), 'ada'),
              (gen_random_uuid(), 'acme', 'old@example.test', 'old@example.test', 'reader', 'ada', now() - interval '50 days', 'revoked', now() - interval '40 days', 'ada');
            insert into levee_parent_invitation (id, parent, address, canonical, role, invited_by, expires_at, state, ended_at, ended_by) values
              (gen_random_uuid(), 'globex', 'hal@example.test', 'hal@example.test', 'reader', 'gus', now() + interval '7 days', 'pending', null, null),
              (gen_random_uuid(), 'globex', 'ida@example.test', 'ida@example.test', 'reader', 'gus', now() + interval '7 days', 'revoked', now(), 'gus');
            """);
        return (owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString);
    }

    private const string Kept = """
        select string_agg(state, ',' order by state) from (select state from levee_invitation union all select state from levee_parent_invitation) i
        """;

    [Fact]
    public async Task Invitations_from_before_the_module_are_kept_and_accepted_once_it_installs_and_the_grants_run()
    {
        var (owner, app) = await InvitedAsync("0.14.0");
        var before = await OwnerScalarAsync(owner, Kept);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(before, await OwnerScalarAsync(owner, Kept));
        Assert.Equal("reader", await AppStepsAsync(app,
            "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'gia', true), set_config('levee.scope', 'acme', true), set_config('levee.joining', 'invited', true)",
            "select array_to_string(o_roles, ',') from levee_invitation_accept(array['gia@example.test'], array['owner', 'reader'], 'owner')"));
        Assert.Equal("reader", await AppStepsAsync(app,
            "select set_config('levee.membered', 'on', true), set_config('levee.subject', 'hal', true), set_config('levee.joining', 'invited', true)",
            "select array_to_string(o_roles, ',') from levee_parent_invitation_accept('globex', array['hal@example.test'], array['owner', 'reader'], 'owner')"));
        Assert.Equal("accepted,accepted,accepted,revoked,revoked,revoked", await OwnerScalarAsync(owner, Kept));
        Assert.Equal(false, await AppStepsAsync(app, "select 1", $"select has_function_privilege('public.levee_invitation_sweep()', 'execute')"));
    }

    /// <summary>
    /// An app that upgrades from before the module without composing it keeps every row (Levee drops nothing of a feature it
    /// doesn't compose), and its role is granted none of their functions.
    /// </summary>
    [Fact]
    public async Task Invitations_an_app_upgrades_without_composing_are_kept_and_reached_by_none_of_its_roles()
    {
        var (owner, app) = await InvitedAsync("0.14.0");
        var before = await OwnerScalarAsync(owner, Kept);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Grants);

        Assert.Equal(before, await OwnerScalarAsync(owner, Kept));
        Assert.Equal(false, await AppStepsAsync(app, "select 1",
            $"select bool_or(has_function_privilege(to_regprocedure(f), 'execute')) from unnest(array['{string.Join("', '", InvitationsSchema.Runtime("public"))}']) f"));
        Assert.Equal(true, await AppStepsAsync(app, "select 1", "select has_function_privilege('public.levee_membership_found(text)', 'execute')"));
    }
}
