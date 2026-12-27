using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>A role's home is fixed where it's defined; what grants at a partition follows the parent it's under now.</summary>
public sealed partial class TenantRoleTests
{
    /// <summary>
    /// A partition standalone (define, assign, invite), then under an organization (whose role is assigned there), then standalone
    /// again: at each step, what grants and what accepting an invitation does.
    /// </summary>
    [Fact]
    public async Task A_roles_home_is_fixed_where_its_defined_and_a_partition_is_granted_by_its_own_and_its_parents_now()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, ada) = (new Person("sol"), new Person("ada"));
        var (m1, m2, m3, m4) = (new Person(Unique("m1")), new Person(Unique("m2")), new Person(Unique("m3")), new Person(Unique("m4")));
        foreach (var person in new[] { m2, m4 })
        {
            ProbeAddresses.Confirmed[person.Subject] = [$"{person.Subject}@example.test"];
        }

        // Standalone: Solo defines its own, assigns it, invites with it.
        var local = (await dispatcher.SendAsync(new DefineRole(Solo, "Local", ["leads.read"]), sol, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, m1.Subject, [local.ToString()]), sol, Ct);
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{m2.Subject}@example.test", [local.ToString()]), sol, Ct);
        var standalone = await dispatcher.SendAsync(new ReadLeads(Solo), m1, Ct);

        // Attached under Acme: Solo's own keeps granting and accepting; new ones go to Acme; Acme's reach Solo.
        await PlaceAsync(db, Solo, Acme);
        var attachedLocal = await dispatcher.SendAsync(new ReadLeads(Solo), m1, Ct);
        var definesAttached = await dispatcher.SendAsync(new DefineRole(Solo, "Another", ["leads.read"]), sol, Ct);
        var editsOwnAttached = await dispatcher.SendAsync(new EditRole(Solo, local, "Local", ["leads.read", "leads.export"]), sol, Ct);
        var accepted = await dispatcher.SendAsync(new AcceptRoles(Solo), m2, Ct);
        var regional = (await dispatcher.SendAsync(new DefineOrgRole(Acme, "Regional", ["leads.assign"]), ada, Ct)).Value;
        var listedAttached = await dispatcher.SendAsync(new ListRoles(Solo), sol, Ct);
        var grantedRegional = await dispatcher.SendAsync(new GrantRoles(Solo, m3.Subject, [regional.ToString()]), ada, Ct);
        await dispatcher.SendAsync(new GrantRoles(Solo, m1.Subject, [local.ToString(), regional.ToString()]), ada, Ct);
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{m4.Subject}@example.test", ["reader", regional.ToString()]), ada, Ct);
        var m3Attached = await dispatcher.SendAsync(new AssignLeads(Solo), m3, Ct);

        // Standalone again: Acme's stop granting there, Solo's own still do; an invitation naming Acme's is refused and stays pending.
        await PlaceAsync(db, Solo, null);
        var m3Detached = await dispatcher.SendAsync(new AssignLeads(Solo), m3, Ct);
        var m3Still = await dispatcher.SendAsync(new ReadLeads(Solo), m3, Ct);
        var m1Detached = await dispatcher.SendAsync(new ExportLeads(Solo), m1, Ct);
        var m1Roles = await dispatcher.SendAsync(new ReadLeads(Solo), m1, Ct);
        var listedDetached = await dispatcher.SendAsync(new ListRoles(Solo), sol, Ct);
        var members = await dispatcher.SendAsync(new PlaceMembers(Solo), sol, Ct);
        var refused = await dispatcher.SendAsync(new AcceptRoles(Solo), m4, Ct);
        var invitations = await dispatcher.SendAsync(new PlaceInvitations(Solo), sol, Ct);
        var regrant = await dispatcher.SendAsync(new GrantRoles(Solo, m3.Subject, [regional.ToString()]), sol, Ct);
        var definesAgain = await dispatcher.SendAsync(new DefineRole(Solo, "Another", ["leads.read"]), sol, Ct);

        Assert.True(standalone.IsSuccess, standalone.Error?.Message);
        Assert.True(attachedLocal.IsSuccess, attachedLocal.Error?.Message);
        Assert.Equal(LeveeErrors.RoleAtParent, definesAttached.Error?.Code);
        Assert.True(editsOwnAttached.IsSuccess, editsOwnAttached.Error?.Message);
        Assert.Equal(local.ToString(), accepted.Value);
        Assert.Equal([ScopeLevel.Parent, ScopeLevel.Partition], listedAttached.Value.Select(r => r.Level));
        Assert.True(grantedRegional.IsSuccess, grantedRegional.Error?.Message);
        Assert.True(m3Attached.IsSuccess, m3Attached.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, m3Detached.Error?.Code);
        Assert.Equal(LeveeErrors.RoleRefused, m3Still.Error?.Code);
        Assert.True(m1Detached.IsSuccess, m1Detached.Error?.Message);
        Assert.Equal(local.ToString(), m1Roles.Value);
        Assert.Equal(["Local"], listedDetached.Value.Select(r => r.Name));
        // What no longer grants here isn't listed: a member holding only it lists none, and re-saving what's shown drops it.
        Assert.Contains($"{m3.Subject}:", members.Value);
        Assert.Contains($"{m1.Subject}:{local}", members.Value);
        Assert.Equal(LeveeErrors.RoleUnknown, refused.Error?.Code);
        // An invitation lists what it was made with, so the one stuck on Acme's role shows why.
        Assert.Contains($"{m4.Subject}@example.test:reader,{regional}:Pending", invitations.Value);
        Assert.Equal(LeveeErrors.RoleUnknown, regrant.Error?.Code);
        Assert.True(definesAgain.IsSuccess, definesAgain.Error?.Message);
    }

    [Fact]
    public async Task Resaving_a_members_shown_set_drops_an_assignment_that_no_longer_reaches_the_partition()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var ada = new Person("ada");
        await PlaceAsync(db, Solo, Acme);
        var regional = (await dispatcher.SendAsync(new DefineOrgRole(Acme, "Regional", ["leads.assign"]), ada, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Solo, "dan", ["reader", regional.ToString()]), ada, Ct);
        await PlaceAsync(db, Solo, null);

        var shown = (await dispatcher.SendAsync(new PlaceMembers(Solo), new Person("sol"), Ct)).Value.Single(m => m.StartsWith("dan:", StringComparison.Ordinal));
        var resaved = await dispatcher.SendAsync(new GrantRoles(Solo, "dan", shown["dan:".Length..].Split(',')), new Person("sol"), Ct);
        await PlaceAsync(db, Solo, Acme);
        var backUnder = await dispatcher.SendAsync(new AssignLeads(Solo), new Person("dan"), Ct);

        Assert.Equal("dan:reader", shown);
        Assert.True(resaved.IsSuccess, resaved.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, backUnder.Error?.Code);
    }

    [Fact]
    public async Task An_organization_ended_takes_its_roles_with_it_so_one_founded_again_under_its_key_starts_with_none()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        const string Initech = "initech";
        const string Ion = "ion";
        await dispatcher.SendAsync(new FoundOrg(Initech, "ivy"), Staff, Ct);
        await PlaceAsync(db, Ion, Initech);
        await OwnerAsync(db.Owner, $"insert into levee_membership (partition, subject, declared_roles) values ('{Ion}', 'ivo', array['owner'])");
        var ivy = new Person("ivy");
        var role = (await dispatcher.SendAsync(new DefineOrgRole(Initech, "Seller", ["leads.read"]), ivy, Ct)).Value;
        await dispatcher.SendAsync(new GrantRoles(Ion, "ian", ["reader", role.ToString()]), ivy, Ct);
        var before = await dispatcher.SendAsync(new ReadLeads(Ion), new Person("ian"), Ct);

        var ended = await dispatcher.SendAsync(new EndOrg(Initech), Staff, Ct);
        await dispatcher.SendAsync(new FoundOrg(Initech, "ivy"), Staff, Ct);
        var listed = await dispatcher.SendAsync(new ListOrgRoles(Initech), ivy, Ct);
        var after = await dispatcher.SendAsync(new ReadLeads(Ion), new Person("ian"), Ct);
        var defined = await dispatcher.SendAsync(new DefineOrgRole(Initech, "Seller", ["leads.read"]), ivy, Ct);

        Assert.True(before.IsSuccess, before.Error?.Message);
        Assert.True(ended.IsSuccess, ended.Error?.Message);
        Assert.Empty(listed.Value);
        Assert.Equal(LeveeErrors.RoleRefused, after.Error?.Code);
        Assert.True(defined.IsSuccess, defined.Error?.Message);
        Assert.NotEqual(role, defined.Value);
    }

    [Fact]
    public async Task A_word_taken_off_assignable_stops_granting_through_every_role_and_refuses_nothing_at_start()
    {
        var db = await DatabaseAsync();
        Guid role;
        using (var host = Build(db))
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            role = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), new Person("sol"), Ct)).Value;
            await dispatcher.SendAsync(new GrantRoles(Solo, "dan", [role.ToString()]), new Person("sol"), Ct);
            Assert.True((await dispatcher.SendAsync(new AssignLeads(Solo), new Person("dan"), Ct)).IsSuccess);
        }

        using var narrowed = Build(db, ["leads.read", "member.read"]);
        await StartChecks.RunAsync(narrowed.Services, Ct);
        var after = narrowed.Services.GetRequiredService<Dispatcher>();
        var assigns = await after.SendAsync(new AssignLeads(Solo), new Person("dan"), Ct);
        var reads = await after.SendAsync(new ReadLeads(Solo), new Person("dan"), Ct);
        var listed = await after.SendAsync(new ListRoles(Solo), new Person("sol"), Ct);

        Assert.Equal(LeveeErrors.RoleRefused, assigns.Error?.Code);
        Assert.True(reads.IsSuccess, reads.Error?.Message);
        Assert.Equal([new RoleSeen(role, "Dispatcher", ScopeLevel.Partition, "leads.read")], listed.Value);
        Assert.Equal("leads.assign,leads.read", await OwnerScalarAsync(db, $"select array_to_string(access, ',') from levee_tenant_role where id = '{role}'"));
    }

    [Fact]
    public async Task An_assignable_word_no_operation_declares_refuses_the_start()
    {
        var db = await DatabaseAsync();
        using var host = Build(db, ["leads.read", "leads.forecast"]);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(host.Services, Ct));

        Assert.Contains(MembershipChecks.AssignableUndeclared.Format("leads.forecast"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invitation_carries_a_tenants_roles_its_inviter_holds_and_accepting_grants_them()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, mia, eve, fay) = (new Person("sol"), new Person("mia"), new Person(Unique("eve")), new Person(Unique("fay")));
        ProbeAddresses.Confirmed[eve.Subject] = [$"{eve.Subject}@example.test"];
        ProbeAddresses.Confirmed[fay.Subject] = [$"{fay.Subject}@example.test", $"{fay.Subject}@work.test"];
        var dispatching = (await dispatcher.SendAsync(new DefineRole(Solo, "Dispatcher", ["leads.assign", "leads.read"]), sol, Ct)).Value;
        var reading = (await dispatcher.SendAsync(new DefineRole(Solo, "Reader", ["leads.read"]), sol, Ct)).Value;

        var beyond = await dispatcher.SendAsync(new InviteRoles(Solo, $"{eve.Subject}@example.test", [dispatching.ToString()]), mia, Ct);
        var unknown = await dispatcher.SendAsync(new InviteRoles(Solo, $"{eve.Subject}@example.test", [Guid.CreateVersion7().ToString()]), sol, Ct);
        var invited = await dispatcher.SendAsync(new InviteRoles(Solo, $"{eve.Subject}@example.test", [dispatching.ToString()]), sol, Ct);
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{fay.Subject}@example.test", ["reader"]), sol, Ct);
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{fay.Subject}@work.test", [reading.ToString()]), mia, Ct);
        var eveJoins = await dispatcher.SendAsync(new AcceptRoles(Solo), eve, Ct);
        var eveAssigns = await dispatcher.SendAsync(new AssignLeads(Solo), eve, Ct);
        var fayJoins = await dispatcher.SendAsync(new AcceptRoles(Solo), fay, Ct);

        Assert.Equal((LeveeErrors.AccessBeyondIssuer, "The caller doesn't hold 'leads.assign', so it can't invite as Dispatcher, which grants it."), (beyond.Error?.Code, beyond.Error?.Message));
        Assert.Equal(LeveeErrors.RoleUnknown, unknown.Error?.Code);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(dispatching.ToString(), eveJoins.Value);
        Assert.True(eveAssigns.IsSuccess, eveAssigns.Error?.Message);
        // Two invitations to two of her addresses: what they name together.
        Assert.Equal($"reader,{reading}", fayJoins.Value);
    }

    /// <summary>
    /// Accepting claims every invitation pending to the person's addresses: one naming a role that grants there no longer refuses
    /// them all, each left pending, the already-direct member's included.
    /// </summary>
    [Fact]
    public async Task One_stale_invitation_among_several_refuses_the_acceptance_and_leaves_each_pending_for_a_direct_member_too()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (sol, ada, fay) = (new Person("sol"), new Person("ada"), new Person(Unique("fay")));
        ProbeAddresses.Confirmed[fay.Subject] = [$"{fay.Subject}@example.test", $"{fay.Subject}@work.test"];
        await PlaceAsync(db, Solo, Acme);
        var regional = (await dispatcher.SendAsync(new DefineOrgRole(Acme, "Regional", ["leads.read"]), ada, Ct)).Value;
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{fay.Subject}@example.test", ["reader"]), sol, Ct);
        await dispatcher.SendAsync(new InviteRoles(Solo, $"{fay.Subject}@work.test", [regional.ToString()]), ada, Ct);
        await PlaceAsync(db, Solo, null);

        var refused = await dispatcher.SendAsync(new AcceptRoles(Solo), fay, Ct);
        var pending = await dispatcher.SendAsync(new PlaceInvitations(Solo), sol, Ct);
        await dispatcher.SendAsync(new GrantRoles(Solo, fay.Subject, ["reader"]), sol, Ct);
        var member = await dispatcher.SendAsync(new AcceptRoles(Solo), fay, Ct);
        var still = await dispatcher.SendAsync(new PlaceInvitations(Solo), sol, Ct);

        Assert.Equal(LeveeErrors.RoleUnknown, refused.Error?.Code);
        Assert.Equal(2, pending.Value.Count(i => i.EndsWith(":Pending", StringComparison.Ordinal)));
        Assert.Equal(LeveeErrors.RoleUnknown, member.Error?.Code);
        Assert.Equal(2, still.Value.Count(i => i.EndsWith(":Pending", StringComparison.Ordinal)));
    }
}
