using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// An organization's member holds a set of roles there, reaching every project under it beside their own there; an invitation
/// at either level holds its acceptor the roles it names. As the runtime role.
/// </summary>
public sealed partial class ParentMembershipTests
{
    [Fact]
    public async Task A_members_roles_in_a_project_are_its_own_and_its_organizations_together_and_an_organizations_grant_replaces_its_set()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, bo) = (new Person("ada"), new Person("bo"));

        var both = await dispatcher.SendAsync(new ProjectRoles(Rocket), bo, Ct);
        var organizations = await dispatcher.SendAsync(new ProjectRoles(Comet), bo, Ct);
        var widened = await dispatcher.SendAsync(new GrantOrgMember(Acme, "bo", "reader,billing"), ada, Ct);
        var wider = await dispatcher.SendAsync(new ProjectRoles(Comet), bo, Ct);
        var narrowed = await dispatcher.SendAsync(new GrantOrgMember(Acme, "bo", "reader"), ada, Ct);
        var billsNoMore = await dispatcher.SendAsync(new ProjectRoles(Comet), bo, Ct);
        var stillDevelops = await dispatcher.SendAsync(new AddProjectNote(Rocket), bo, Ct);

        Assert.Equal("billing,developer", both.Value);
        Assert.Equal("billing", organizations.Value);
        Assert.True(widened.IsSuccess, widened.Error?.Message);
        Assert.Equal("billing,reader", wider.Value);
        Assert.True(narrowed.IsSuccess, narrowed.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, billsNoMore.Error?.Code);
        Assert.True(stillDevelops.IsSuccess, stillDevelops.Error?.Message);
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task An_organizations_member_alone_accepting_a_projects_invitation_holds_its_roles_there_beside_the_organizations()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, eve) = (new Person("ada"), new Person($"eve-{Guid.NewGuid():N}"));
        ProbeAddresses.Confirmed[eve.Subject] = [$"{eve.Subject}@example.test"];
        Assert.True((await dispatcher.SendAsync(new GrantOrgMember(Acme, eve.Subject, "reader"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new InviteToProject(Comet, $"{eve.Subject}@example.test", "developer"), ada, Ct)).IsSuccess);

        var joined = await dispatcher.SendAsync(new JoinProject(Comet), eve, Ct);

        Assert.Equal(new OrgSeen(1, "developer", "reader"), joined.Value);
        Assert.Equal("developer", await OwnerScalarAsync(db,
            $"select array_to_string(declared_roles, ',') from levee_membership where partition = '{Comet}' and subject = '{eve.Subject}'"));
    }

    [Fact]
    public async Task Every_pending_invitation_to_an_organization_for_a_persons_addresses_is_accepted_together()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (ada, fay) = (new Person("ada"), new Person($"fay-{Guid.NewGuid():N}"));
        var (work, home) = ($"{fay.Subject}@work.test", $"{fay.Subject}@home.test");
        ProbeAddresses.Confirmed[fay.Subject] = [work, home];
        Assert.True((await dispatcher.SendAsync(new InviteToOrg(Acme, work, "billing"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new InviteToOrg(Acme, home, "reader"), ada, Ct)).IsSuccess);

        var joined = await dispatcher.SendAsync(new JoinOrg(Acme), fay, Ct);

        Assert.Equal("billing,reader", joined.Value?.Role);
        Assert.Equal($"ada:owner,bo:billing,{fay.Subject}:billing,reader", await OrgMembersAsync(db, Acme));
        Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_parent_invitation where parent = '{Acme}' and state = 'pending'"));
    }

    /// <summary>A project's write holds the organization's membership row it was admitted by, so changing that member's set there waits for its commit.</summary>
    [Fact]
    public async Task Replacing_a_set_at_the_organization_waits_for_a_project_write_its_roles_admitted()
    {
        var db = await DatabaseAsync();
        var (project, projectTx) = await AsMemberAsync(db.App, "bo", Comet, readOnly: false);
        await using (project)
        {
            Assert.Equal(new[] { "billing" }, await ScalarAsync(project, projectTx, "select o_parent_roles from public.levee_membership_pin_inherited()"));
            var (org, orgTx) = await AsMemberAsync(db.App, "ada", "", readOnly: false);
            await using (org)
            {
                await ScalarAsync(org, orgTx, $"select public.levee_parent_membership_pin('{Acme}')");
                var replace = ScalarAsync(org, orgTx, "select public.levee_parent_membership_grant('bo', array['reader'], array[]::uuid[], 'owner')");
                await Task.Delay(200, Ct);
                Assert.False(replace.IsCompleted);
                await projectTx.CommitAsync(Ct);
                await replace;
                await orgTx.CommitAsync(Ct);
            }
        }
        var (after, afterTx) = await AsMemberAsync(db.App, "bo", Comet, readOnly: true);
        await using (after)
        {
            Assert.Equal(new[] { "reader" }, await ScalarAsync(after, afterTx, "select o_parent_roles from public.levee_membership_pin_inherited()"));
        }
    }
}
