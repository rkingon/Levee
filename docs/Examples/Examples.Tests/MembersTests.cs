using Examples.Composition;
using Examples.Contracts;
using Examples.Tests.Declared;
using Examples.Tool;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Net;

namespace Examples.Tests;

/// <summary>A person in several tenants: its memberships decide where it may work, and an owner adds others.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class MembersTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private async Task FirstOwnerAsync(string tenant, string subject)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var transaction = await owner.BeginTransactionAsync(Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, tenant, subject, ["owner"], Ct);
        await transaction.CommitAsync(Ct);
    }

    [Fact]
    public async Task An_owner_adds_a_member_who_then_works_there_and_nowhere_else()
    {
        var (acme, globex) = ($"acme-{Guid.NewGuid():N}", $"globex-{Guid.NewGuid():N}");
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        await FirstOwnerAsync(acme, ada.Subject);
        await FirstOwnerAsync(globex, ada.Subject);

        var before = await Dispatcher.SendAsync(new MyTenants(), bo, Ct);
        var invited = await Dispatcher.SendAsync(new GrantMember(acme, bo.Subject, [MemberRole.Member]), ada, Ct);
        var byMember = await Dispatcher.SendAsync(new GrantMember(acme, $"cy-{Guid.NewGuid():N}", [MemberRole.Owner]), bo, Ct);
        var elsewhere = await Dispatcher.SendAsync(new GrantMember(globex, bo.Subject, [MemberRole.Owner]), bo, Ct);
        var after = await Dispatcher.SendAsync(new MyTenants(), bo, Ct);
        var adas = await Dispatcher.SendAsync(new MyTenants(), ada, Ct);

        Assert.Empty(before.Value);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.RoleRefused), (byMember.Error!.Kind, byMember.Error.Code));
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.NotAMember), (elsewhere.Error!.Kind, elsewhere.Error.Code));
        Assert.Equal([(acme, "member")], after.Value.Select(Shown));
        Assert.Equal([(acme, "owner"), (globex, "owner")], adas.Value.Select(Shown).OrderBy(t => t.Item1, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_tenant_defines_a_role_of_its_own_and_a_member_holding_it_does_what_it_grants()
    {
        var acme = $"acme-{Guid.NewGuid():N}";
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        await FirstOwnerAsync(acme, ada.Subject);

        var unassignable = await Dispatcher.SendAsync(new DefineRole(acme, "Co-owner", ["owner"]), ada, Ct);
        var viewer = await Dispatcher.SendAsync(new DefineRole(acme, "Viewer", ["member"]), ada, Ct);
        var granted = await Dispatcher.SendAsync(new GrantRoles(acme, bo.Subject, [], [viewer.Value]), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListRoles(acme), bo, Ct);
        var defines = await Dispatcher.SendAsync(new DefineRole(acme, "Mine", ["member"]), bo, Ct);
        var bosAccess = await Dispatcher.SendAsync(new MyAccess(acme), bo, Ct);
        var adasAccess = await Dispatcher.SendAsync(new MyAccess(acme), ada, Ct);

        Assert.Equal(LeveeErrors.AccessUnassignable, unassignable.Error?.Code);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        var seen = Assert.Single(listed.Value);
        Assert.Equal((viewer.Value, "Viewer", "member", false), (seen.Id, seen.Name, string.Join(",", seen.Access), seen.Organizations));
        Assert.Equal(LeveeErrors.RoleRefused, defines.Error?.Code);
        // What each may do in the tenant, for a page hiding the rest.
        Assert.Equal(["member"], bosAccess.Value);
        Assert.Equal(["member", "owner"], adasAccess.Value);
    }

    /// <summary>A person signed in through Identity, the address they proved confirmed; none when <paramref name="confirmed"/> is false.</summary>
    private async Task<Person> SignedUpAsync(string email, bool confirmed = true)
    {
        using var scope = pipeline.Host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser { Email = email, EmailConfirmed = confirmed };
        user.UserName = user.Id;
        Assert.True((await users.CreateAsync(user)).Succeeded);
        return new Person(user.Id);
    }

    private static (string Tenant, string Roles) Shown(MyTenant tenant) => (tenant.Tenant, string.Join(",", tenant.Roles));

    /// <summary>
    /// Invites <paramref name="address"/>, its email answered by the vendor and delivered before it returns: a delivery left to
    /// retry would take an answer another test queued.
    /// </summary>
    private async Task<Result<TenantInvitation>> InvitedAsync(string tenant, string address, MemberRole role, Person by)
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var invited = await Dispatcher.SendAsync(new InviteMember(tenant, address, [role]), by, Ct);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!pipeline.Mail.Sent.Any(s => s.SendId?.StartsWith($"invitation:{invited.Value.Id}:", StringComparison.Ordinal) == true))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the invitation's email.");
            await Task.Delay(100, Ct);
        }
        return invited;
    }

    /// <summary>
    /// Invites <paramref name="address"/> to own <paramref name="organization"/>, its email answered and delivered before it
    /// returns, as <see cref="InvitedAsync"/>'s is: left to its job, the send finds no answer, and its retry takes the one the
    /// next test queued.
    /// </summary>
    private async Task<string> OrganizationInvitedAsync(string organization, string address, Principal by)
    {
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var invited = await Dispatcher.SendAsync(new AdminInviteToOrganization(organization, address, [MemberRole.Owner]), by, Ct);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        // Delivered by the job its invitation enqueued, through the organization's own delivery.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!pipeline.Mail.Sent.Any(s => s.SendId?.StartsWith($"organization-invitation:{invited.Value}:", StringComparison.Ordinal) == true))
        {
            Assert.True(DateTime.UtcNow < deadline, "Waited 30s for the organization invitation's email.");
            await Task.Delay(100, Ct);
        }
        return pipeline.Mail.Sent.Single(s => s.SendId?.StartsWith($"organization-invitation:{invited.Value}:", StringComparison.Ordinal) == true).Body;
    }

    [Fact]
    public async Task A_person_founds_a_tenant_as_its_owner_and_a_taken_one_is_refused()
    {
        var (tenant, ada, bo) = ($"initech-{Guid.NewGuid():N}", new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));

        var founded = await Dispatcher.SendAsync(new FoundTenant(tenant, "Core"), ada, Ct);
        var again = await Dispatcher.SendAsync(new FoundTenant(tenant, "Mine now"), bo, Ct);
        var adas = await Dispatcher.SendAsync(new MyTenants(), ada, Ct);

        Assert.Equal((tenant, "owner"), Shown(founded.Value));
        Outcomes.Failed(again, ErrorKind.Conflict, LeveeErrors.Taken);
        Assert.Contains((tenant, "owner"), adas.Value.Select(Shown));
    }

    [Fact]
    public async Task A_person_opens_an_account_of_their_own_where_a_second_member_is_refused()
    {
        // The Host's pipeline and database, under the policy of an app with accounts alone.
        var accounts = ActivatorUtilities.CreateInstance<Dispatcher>(pipeline.Host.Services, new OwnAccountPolicy());
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        CreateNote Note() => new(Guid.CreateVersion7(), ada.Subject, "In ada's account");

        var byBo = await accounts.SendAsync(new OpenAccount(ada.Subject), bo, Ct);
        var opened = await accounts.SendAsync(new OpenAccount(ada.Subject), ada, Ct);
        var again = await accounts.SendAsync(new OpenAccount(ada.Subject), ada, Ct);
        await FirstOwnerAsync(ada.Subject, bo.Subject);
        var adas = await accounts.SendAsync(Note(), ada, Ct);
        var bos = await accounts.SendAsync(Note(), bo, Ct);
        var bosByKind = await Dispatcher.SendAsync(Note(), bo, Ct);
        var closedByBo = await accounts.SendAsync(new CloseAccount(ada.Subject), bo, Ct);
        var deletedByBo = await accounts.SendAsync(new DeleteAccount(ada.Subject), bo, Ct);

        Outcomes.Failed(byBo, ErrorKind.Forbidden, "access.denied");
        Assert.True(opened.IsSuccess, opened.Error?.Message);
        Outcomes.Failed(again, ErrorKind.Conflict, LeveeErrors.Taken);
        Assert.True(adas.IsSuccess, adas.Error?.Message);
        Outcomes.Failed(bos, ErrorKind.Forbidden, "access.denied");
        // A member there all the same: it's the policy's comparison that refuses them, and one granting by kind doesn't.
        Assert.True(bosByKind.IsSuccess, bosByKind.Error?.Message);
        // Only its person closes an account: the policy's comparison again, before anything is held.
        Outcomes.Failed(closedByBo, ErrorKind.Forbidden, "access.denied");
        Outcomes.Failed(deletedByBo, ErrorKind.Forbidden, "access.denied");
    }

    [Fact]
    public async Task An_owner_invites_an_address_and_the_person_who_verified_it_accepts()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await FirstOwnerAsync(tenant, ada.Subject);
        var email = $"bo-{Guid.NewGuid():N}@example.test";
        var bo = await SignedUpAsync(email);
        // The same address given and never proved: it matches nothing.
        var claimant = await SignedUpAsync(email.ToUpperInvariant(), confirmed: false);

        var invited = await InvitedAsync(tenant, email, MemberRole.Member, ada);
        var mine = await Dispatcher.SendAsync(new MyInvitations(), bo, Ct);
        var byClaimant = await Dispatcher.SendAsync(new AcceptInvitation(tenant), claimant, Ct);
        // Following the email's link while signed in as another account: told so, rather than that there's no invitation.
        var byLink = await Dispatcher.SendAsync(new AcceptInvitation(tenant, invited.Value.Id), claimant, Ct);
        var accepted = await Dispatcher.SendAsync(new AcceptInvitation(tenant, invited.Value.Id), bo, Ct);
        var listed = await Dispatcher.SendAsync(new ListInvitations(tenant), ada, Ct);

        Assert.Equal(InvitationStatus.Pending, invited.Value.Status);
        Assert.Equal([(invited.Value.Id, tenant, "member", invited.Value.ExpiresAt)], mine.Value.Select(i => (i.Id, i.Tenant, string.Join(",", i.Roles), i.ExpiresAt)));
        Outcomes.Failed(byClaimant, ErrorKind.Forbidden, LeveeErrors.Uninvited);
        Outcomes.Failed(byLink, ErrorKind.Forbidden, LeveeErrors.InvitationAnotherAddress);
        Assert.Equal((tenant, "member"), Shown(accepted.Value));
        Assert.Equal([InvitationStatus.Accepted], listed.Value.Select(i => i.Status));
    }

    [Fact]
    public async Task An_invitation_declined_or_revoked_is_no_longer_accepted()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await FirstOwnerAsync(tenant, ada.Subject);
        var (cyEmail, deeEmail) = ($"cy-{Guid.NewGuid():N}@example.test", $"dee-{Guid.NewGuid():N}@example.test");
        var (cy, dee) = (await SignedUpAsync(cyEmail), await SignedUpAsync(deeEmail));
        var toCy = await InvitedAsync(tenant, cyEmail, MemberRole.Member, ada);
        var toDee = await InvitedAsync(tenant, deeEmail, MemberRole.Member, ada);

        var declined = await Dispatcher.SendAsync(new DeclineInvitation(toCy.Value.Id), cy, Ct);
        var revoked = await Dispatcher.SendAsync(new RevokeInvitation(tenant, toDee.Value.Id), ada, Ct);
        var cyAccepts = await Dispatcher.SendAsync(new AcceptInvitation(tenant), cy, Ct);
        var deeAccepts = await Dispatcher.SendAsync(new AcceptInvitation(tenant), dee, Ct);

        Assert.True(declined.Value);
        Assert.True(revoked.Value);
        Outcomes.Failed(cyAccepts, ErrorKind.Forbidden, LeveeErrors.Uninvited);
        Outcomes.Failed(deeAccepts, ErrorKind.Forbidden, LeveeErrors.Uninvited);
    }

    [Fact]
    public async Task An_invitations_email_is_the_apps_own_sent_once_it_commits()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await FirstOwnerAsync(tenant, ada.Subject);

        // Delivered by the job enqueued with it, as the platform's sender.
        var invited = await InvitedAsync(tenant, $"eve-{Guid.NewGuid():N}@example.test", MemberRole.Member, ada);
        pipeline.Mail.Answers(HttpStatusCode.Accepted);
        var expires = invited.Value.ExpiresAt.AddDays(1);
        var resent = await Dispatcher.SendAsync(new SendInvitationEmail(invited.Value.Id, "eve@example.test", tenant, "member", expires, ada.Subject,
            $"invitation:{invited.Value.Id}:{expires.ToUnixTimeMilliseconds()}"), new SystemPrincipal(InvitationSender.Subject), Ct);

        Assert.True(resent.IsSuccess, resent.Error?.Message);
        // Addressed to whom it invites: the vendor is handed the address the invitation names.
        Assert.Contains("\"to\":\"eve-", pipeline.Mail.Sent.Single(s => s.SendId?.StartsWith($"invitation:{invited.Value.Id}:", StringComparison.Ordinal) == true
            && s.SendId != $"invitation:{invited.Value.Id}:{expires.ToUnixTimeMilliseconds()}").Body, StringComparison.Ordinal);
        Assert.Contains(pipeline.Mail.Sent, s => s.SendId == $"invitation:{invited.Value.Id}:{expires.ToUnixTimeMilliseconds()}");
    }

    [Fact]
    public async Task An_organizations_invitation_is_emailed_by_its_own_operation()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var (invitation, expires) = (Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(7));
        var sendId = $"organization-invitation:{invitation}:{expires.ToUnixTimeMilliseconds()}";
        pipeline.Mail.Answers(HttpStatusCode.Accepted);

        var sent = await Dispatcher.SendAsync(new SendOrganizationInvitationEmail(invitation, "eve@example.test", organization, "owner", expires, "kim", sendId),
            new SystemPrincipal(InvitationSender.Subject), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.Contains("\"to\":\"eve@example.test\"", pipeline.Mail.Sent.Single(s => s.SendId == sendId).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_organizations_invitation_staff_make_is_emailed_to_whom_it_invites_from_the_organization()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var staff = new Operator($"ops-{Guid.NewGuid():N}");
        await Owner.RunAsync(pipeline, $"""
            select set_config('levee.platform', 'on', true);
            insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
            """, Ct);
        var email = $"hal-{Guid.NewGuid():N}@example.test";

        var sent = await OrganizationInvitedAsync(organization, email, staff);

        Assert.Contains($"\"to\":\"{email}\"", sent, StringComparison.Ordinal);
        Assert.Contains($"\"account\":\"{organization}\"", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_organizations_owner_registers_its_client_and_its_admission_reads_the_organization()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        await Owner.RunAsync(pipeline, $"insert into levee_scope_parent (partition, parent) values ('{organization}-help', '{organization}')", Ct);
        Assert.True((await Dispatcher.SendAsync(new CreateOrganization(organization, ada.Subject), new SystemPrincipal("signup"), Ct)).IsSuccess);

        var registered = await Dispatcher.SendAsync(new RegisterOrganizationClient(Guid.CreateVersion7(), organization), ada, Ct);
        var stranger = await Dispatcher.SendAsync(new RegisterOrganizationClient(Guid.CreateVersion7(), organization), bo, Ct);
        var admitted = await Dispatcher.SendAsync(new AdmitOrganizationClient(organization), SignInCallers.ParentClientAdmission(organization), Ct);
        var elsewhere = await Dispatcher.SendAsync(new AdmitOrganizationClient($"{organization}-other"), SignInCallers.ParentClientAdmission(organization), Ct);

        Assert.StartsWith("examples_", registered.Value.ClientId, StringComparison.Ordinal);
        Outcomes.Failed(stranger, ErrorKind.Forbidden, LeveeErrors.NotAMember);
        Assert.True(admitted.Value);
        Outcomes.Failed(elsewhere, ErrorKind.Forbidden, LeveeErrors.ParentElsewhere);
    }

    [Fact]
    public async Task An_organizations_owner_grants_a_member_who_reaches_every_project_under_it()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var project = $"{organization}-help";
        var (ada, bo, cy) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"), new Person($"cy-{Guid.NewGuid():N}"));
        await Owner.RunAsync(pipeline, $"insert into levee_scope_parent (partition, parent) values ('{project}', '{organization}')", Ct);

        var created = await Dispatcher.SendAsync(new CreateOrganization(organization, ada.Subject), new SystemPrincipal("signup"), Ct);
        var again = await Dispatcher.SendAsync(new CreateOrganization(organization, cy.Subject), new SystemPrincipal("signup"), Ct);
        var granted = await Dispatcher.SendAsync(new GrantOrganizationMember(organization, bo.Subject, [MemberRole.Member]), ada, Ct);
        var members = await Dispatcher.SendAsync(new OrganizationMembers(organization), bo, Ct);
        var byMember = await Dispatcher.SendAsync(new GrantOrganizationMember(organization, cy.Subject, [MemberRole.Owner]), bo, Ct);
        // In the project, bo's role is the organization's: it reaches it, and doesn't grant an owner's write there.
        var inProject = await Dispatcher.SendAsync(new GrantMember(project, cy.Subject, [MemberRole.Owner]), bo, Ct);
        var stranger = await Dispatcher.SendAsync(new OrganizationMembers(organization), cy, Ct);
        var uninvited = await Dispatcher.SendAsync(new AcceptOrganizationInvitation(organization), cy, Ct);

        Assert.True(created.IsSuccess, created.Error?.Message);
        Outcomes.Failed(again, ErrorKind.Conflict, LeveeErrors.Taken);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal([(ada.Subject, "owner"), (bo.Subject, "member")], members.Value.Select(m => (m.Subject, string.Join(",", m.Roles))).OrderBy(m => m.Item2, StringComparer.Ordinal).Reverse());
        Outcomes.Failed(byMember, ErrorKind.Forbidden, LeveeErrors.RoleRefused);
        Outcomes.Failed(inProject, ErrorKind.Forbidden, LeveeErrors.RoleRefused);
        Outcomes.Failed(stranger, ErrorKind.Forbidden, LeveeErrors.NotAMember);
        Outcomes.Failed(uninvited, ErrorKind.Forbidden, LeveeErrors.Uninvited);
    }

    [Fact]
    public async Task An_organizations_owner_renames_it_at_its_level_and_a_member_whose_role_grants_no_rename_doesnt()
    {
        var (acme, globex) = ($"org-{Guid.NewGuid():N}", $"org-{Guid.NewGuid():N}");
        var (ada, bo) = (new Person($"ada-{Guid.NewGuid():N}"), new Person($"bo-{Guid.NewGuid():N}"));
        await Owner.RunAsync(pipeline, $"""
            create table if not exists organization_profiles ("OrganizationId" text primary key, name text not null);
            {LeveeSchema.ParentWrites("organization_profiles", "OrganizationId")}
            insert into organization_profiles values ('{acme}', 'Acme'), ('{globex}', 'Globex');
            """, Ct);
        await Dispatcher.SendAsync(new CreateOrganization(acme, ada.Subject), new SystemPrincipal("signup"), Ct);
        await Dispatcher.SendAsync(new CreateOrganization(globex, $"dee-{Guid.NewGuid():N}"), new SystemPrincipal("signup"), Ct);
        await Dispatcher.SendAsync(new GrantOrganizationMember(acme, bo.Subject, [MemberRole.Member]), ada, Ct);

        var renamed = await Dispatcher.SendAsync(new RenameOrganization(acme, "Acme Inc"), ada, Ct);
        var byMember = await Dispatcher.SendAsync(new RenameOrganization(acme, "Bo's"), bo, Ct);
        var elsewhere = await Dispatcher.SendAsync(new RenameOrganization(globex, "Ada's"), ada, Ct);

        Assert.Equal(1, renamed.Value);
        Outcomes.Failed(byMember, ErrorKind.Forbidden, LeveeErrors.RoleRefused);
        Outcomes.Failed(elsewhere, ErrorKind.Forbidden, LeveeErrors.NotAMember);
        Assert.Equal("Acme Inc|Globex", await Owner.RunAsync(pipeline,
            $"""select string_agg(name, '|' order by name) from organization_profiles where "OrganizationId" in ('{acme}', '{globex}')""", Ct));
    }

    [Fact]
    public async Task The_platforms_staff_close_an_organization_its_members_and_its_profile_ending_together()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var staff = new Operator($"ops-{Guid.NewGuid():N}");
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await Owner.RunAsync(pipeline, $"""
            create table if not exists organization_profiles ("OrganizationId" text primary key, name text not null);
            {LeveeSchema.ParentWrites("organization_profiles", "OrganizationId")}
            insert into organization_profiles values ('{organization}', 'Acme');
            """, Ct);
        await Owner.RunAsync(pipeline, $"""
            select set_config('levee.platform', 'on', true);
            insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
            """, Ct);
        await Dispatcher.SendAsync(new CreateOrganization(organization, ada.Subject), new SystemPrincipal("signup"), Ct);

        var closed = await Dispatcher.SendAsync(new CloseOrganization(organization), staff, Ct);
        var members = await Dispatcher.SendAsync(new AdminOrganizationMembers(organization), staff, Ct);
        var byFormerOwner = await Dispatcher.SendAsync(new OrganizationMembers(organization), ada, Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Empty(members.Value);
        Outcomes.Failed(byFormerOwner, ErrorKind.Forbidden, LeveeErrors.NotAMember);
        Assert.Equal("0", await Owner.RunAsync(pipeline,
            $"""select count(*)::text from organization_profiles where "OrganizationId" = '{organization}'""", Ct));
    }

    [Fact]
    public async Task The_platforms_staff_invite_a_new_organizations_first_owner_who_accepts_at_its_level()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var staff = new Operator($"ops-{Guid.NewGuid():N}");
        await Owner.RunAsync(pipeline, $"""
            select set_config('levee.platform', 'on', true);
            insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{staff.Subject}', now());
            """, Ct);
        var email = $"gia-{Guid.NewGuid():N}@example.test";
        var gia = await SignedUpAsync(email);

        await OrganizationInvitedAsync(organization, email, staff);
        var accepted = await Dispatcher.SendAsync(new AcceptOrganizationInvitation(organization), gia, Ct);
        var members = await Dispatcher.SendAsync(new AdminOrganizationMembers(organization), staff, Ct);
        // A member's reach is their own organizations: the platform's read is never theirs.
        var byMember = await Dispatcher.SendAsync(new AdminOrganizationMembers(organization), gia, Ct);

        Assert.Equal((organization, "owner"), Shown(accepted.Value));
        Assert.Equal([(gia.Subject, "owner")], members.Value.Select(m => (m.Subject, string.Join(",", m.Roles))));
        Assert.False(byMember.IsSuccess);
    }

    [Fact]
    public async Task The_back_office_the_Tool_registers_invites_an_organizations_first_owner_where_platform_admin_alone_cant()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var email = $"hal-{Guid.NewGuid():N}@example.test";
        var registered = new BackOffice($"backoffice-{Guid.NewGuid():N}", OwnerWork.PlatformAccess.ToHashSet(StringComparer.Ordinal));
        var platformAdminAlone = registered with { Access = new HashSet<string>(["platform-admin"], StringComparer.Ordinal) };
        // The back office is recorded as an operator, which this app admits only from its operators.
        await Owner.RunAsync(pipeline, $"""
            select set_config('levee.platform', 'on', true);
            insert into operators ("Id", "Subject", "AddedAt") values (gen_random_uuid(), '{registered.Subject}', now());
            """, Ct);

        var refused = await Dispatcher.SendAsync(new AdminInviteToOrganization(organization, email, [MemberRole.Owner]), platformAdminAlone, Ct);
        await OrganizationInvitedAsync(organization, email, registered);

        Outcomes.Failed(refused, ErrorKind.Forbidden, LeveeErrors.AccessBeyondIssuer);
    }

    [Fact]
    public async Task The_last_owner_stays()
    {
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Person($"ada-{Guid.NewGuid():N}");
        await FirstOwnerAsync(tenant, ada.Subject);

        var demoted = await Dispatcher.SendAsync(new GrantMember(tenant, ada.Subject, [MemberRole.Member]), ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.LastOwner), (demoted.Error!.Kind, demoted.Error.Code));
    }
}
