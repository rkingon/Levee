using Levee.Admin;
using Levee.Organizations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee's own directory and invitation operations, through the dispatcher as the Host sends them: the app's staff record's
/// alone, a destructive one run only once its very call is approved, the founding hook in the founding's transaction.
/// </summary>
public sealed partial class ParentAdministrationTests
{
    /// <summary>Approves exactly the calls a test approved, each once, by their whole input.</summary>
    private sealed class ApprovedCalls : IApprovals
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Approved = new();

        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Asked = new();

        public Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct) =>
            Task.FromResult(Approved.TryRemove(asked.Hash, out _) ? ApprovalSpend.Spent : ApprovalSpend.Unapproved);

        public bool Stands(ApprovalAsked asked) => true;

        public Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct)
        {
            Asked[asked.Input] = asked.Hash;
            return Task.FromResult<ApprovalPending>(new ApprovalPending.Kept(asked.Hash));
        }
    }

    /// <summary>The app's own organization row, made in the founding's transaction; refused for an owner named "refused".</summary>
    private sealed class OrgRows(IAmbientTransaction ambient) : IParentFounding
    {
        public async Task<Result<Unit>> FoundAsync(string parent, string owner, OperationContext context, CancellationToken ct)
        {
            if (owner == "refused")
            {
                return Error.Validation("acme.no_row", "No.");
            }
            var (connection, transaction) = ambient.Current!.Value;
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "insert into org_rows (organization_id, owner) values (@id, @owner)";
            command.Parameters.Add(new Npgsql.NpgsqlParameter("id", parent));
            command.Parameters.Add(new Npgsql.NpgsqlParameter("owner", owner));
            await command.ExecuteNonQueryAsync(ct);
            return Unit.Value;
        }
    }

    private static string Shown(OrganizationListed o) => $"{o.Organization}:{o.Members}:{string.Join('|', o.Owners)}:{o.Projects}:{o.PendingInvitations}";

    private static IHost Admin(Database db) => Build(db, strict: true, services: s =>
    {
        s.AddScoped<IApprovals, ApprovedCalls>();
        s.AddScoped<IParentFounding, OrgRows>();
    });

    [Fact]
    public async Task Staff_list_found_and_administer_organizations_through_levees_own_operations_and_no_one_else_does()
    {
        var db = await DatabaseAsync();
        using var host = Admin(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffMember("sam", "s1");

        var listed = await dispatcher.SendAsync(new Levee.Admin.ListOrganizations(), sam, Ct);
        var founded = await dispatcher.SendAsync(new Levee.Admin.FoundOrganization(Globex, "gus"), sam, Ct);
        var members = await dispatcher.SendAsync(new Levee.Admin.ListMembers(Acme), sam, Ct);
        var tooMany = await dispatcher.SendAsync(new Levee.Admin.ListOrganizations(Limit: 101), sam, Ct);
        var notStaff = await dispatcher.SendAsync(new Levee.Admin.ListOrganizations(), new OrgStaff("sam"), Ct);
        var member = await dispatcher.SendAsync(new Levee.Admin.ListMembers(Acme), new Person("ada"), Ct);

        Assert.Equal(["acme:2:ada:1:0"], listed.Value.Organizations.Select(Shown));
        Assert.True(founded.IsSuccess, founded.Error?.Message);
        Assert.Equal("gus:owner", await OrgMembersAsync(db, Globex));
        Assert.Equal("gus", await OwnerScalarAsync(db, $"select owner from org_rows where organization_id = '{Globex}'"));
        Assert.Equal(["ada:owner", "bo:reader"], members.Value.Select(m => $"{m.Subject}:{string.Join(",", m.Roles.Cast<DeclaredOrganizationRole>().Select(r => r.Name))}"));
        Assert.Equal(LeveeErrors.InvalidInput, tooMany.Error?.Code);
        Assert.Equal(LeveeErrors.StaffOnly, notStaff.Error?.Code);
        Assert.False(member.IsSuccess);
    }

    [Fact]
    public async Task A_founding_refused_on_either_side_leaves_neither_the_apps_row_nor_a_member()
    {
        var db = await DatabaseAsync();
        using var host = Admin(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffMember("sam", "s1");

        var taken = await dispatcher.SendAsync(new Levee.Admin.FoundOrganization(Acme, "gus"), sam, Ct);
        var refused = await dispatcher.SendAsync(new Levee.Admin.FoundOrganization(Initech, "refused"), sam, Ct);

        Assert.Equal(LeveeErrors.Taken, taken.Error?.Code);
        Assert.Equal((AdminErrors.FoundingRefused, "No."), (refused.Error?.Code, refused.Error?.Message));
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from org_rows"));
        Assert.Equal("ada:owner,bo:reader", await OrgMembersAsync(db, Acme));
        Assert.Equal("", await OrgMembersAsync(db, Initech));
    }

    /// <summary>A grant and a revocation run once a person approves that very call: unapproved, or changed since, nothing is done.</summary>
    [Fact]
    public async Task A_grant_or_revocation_runs_only_once_its_very_call_is_approved()
    {
        var db = await DatabaseAsync();
        using var host = Admin(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffMember("sam", "s1");

        var unapproved = await dispatcher.SendAsync(new Levee.Admin.GrantMember(Acme, "cy", [new DeclaredOrganizationRole("reader")]), sam, Ct);
        Assert.True(unapproved.Error?.Code == LeveeErrors.ApprovalRequired, unapproved.Error?.Message);
        ApprovedCalls.Approved[ApprovedCalls.Asked.Single(a => a.Key.Contains("\"cy\"", StringComparison.Ordinal) && a.Key.Contains("reader", StringComparison.Ordinal)).Value] = true;
        var changed = await dispatcher.SendAsync(new Levee.Admin.GrantMember(Acme, "cy", [new DeclaredOrganizationRole("owner")]), sam, Ct);
        var approved = await dispatcher.SendAsync(new Levee.Admin.GrantMember(Acme, "cy", [new DeclaredOrganizationRole("reader")]), sam, Ct);
        var again = await dispatcher.SendAsync(new Levee.Admin.GrantMember(Acme, "cy", [new DeclaredOrganizationRole("reader")]), sam, Ct);
        var undeclared = await dispatcher.SendAsync(new Levee.Admin.GrantMember(Acme, "cy", [new DeclaredOrganizationRole("admin")]), sam, Ct);
        var revoke = await dispatcher.SendAsync(new Levee.Admin.RevokeMember(Acme, "ada"), sam, Ct);

        Assert.Equal(LeveeErrors.ApprovalRequired, unapproved.Error?.Code);
        Assert.Equal(LeveeErrors.ApprovalRequired, changed.Error?.Code);
        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal(LeveeErrors.ApprovalRequired, again.Error?.Code);
        Assert.Equal(LeveeErrors.ApprovalRequired, undeclared.Error?.Code);
        Assert.Equal(LeveeErrors.ApprovalRequired, revoke.Error?.Code);
        Assert.Equal("ada:owner,bo:reader,cy:reader", await OrgMembersAsync(db, Acme));
    }

    [Fact]
    public async Task Staff_invite_list_and_revoke_an_organizations_invitations_through_levees_own_operations()
    {
        var db = await DatabaseAsync();
        using var host = Admin(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffMember("sam", "s1");

        var invited = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Globex, "Gia@Example.test", [new DeclaredOrganizationRole("owner")]), sam, Ct);
        var tooLong = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Globex, "gia@example.test", [new DeclaredOrganizationRole("owner")], Days: 31), sam, Ct);
        var noRole = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Globex, "gia@example.test", [new DeclaredOrganizationRole("admin")]), sam, Ct);
        var none = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Globex, "gia@example.test", []), sam, Ct);
        var listed = await dispatcher.SendAsync(new Levee.Admin.ListInvitations(Globex), sam, Ct);
        var directory = await dispatcher.SendAsync(new Levee.Admin.ListOrganizations(), sam, Ct);
        var revoke = await dispatcher.SendAsync(new Levee.Admin.RevokeInvitation(Globex, invited.Value), sam, Ct);

        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(LeveeErrors.InvalidInput, tooLong.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, noRole.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, none.Error?.Code);
        Assert.Equal([(invited.Value, "Gia@Example.test", "owner", "sam", "pending")], listed.Value.Select(i => (i.Id, i.Address, string.Join(",", i.Roles.Cast<DeclaredOrganizationRole>().Select(r => r.Name)), i.InvitedBy, i.State)));
        Assert.Contains("globex:0::0:1", directory.Value.Organizations.Select(Shown));
        Assert.True(revoke.Error?.Code == LeveeErrors.ApprovalRequired, revoke.Error?.Message);
    }

    [Fact]
    public async Task Staff_name_an_organizations_own_role_by_its_id_on_the_wire_both_ways()
    {
        var db = await DatabaseAsync();
        var role = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, $"insert into levee_tenant_role (id, parent, name, access) values ('{role}', '{Acme}', 'Viewer', array['project.read'])");
        using var host = Admin(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffMember("sam", "s1");
        var grant = new Levee.Admin.GrantMember(Acme, "kit", [new TenantOrganizationRole(role), new DeclaredOrganizationRole("reader")]);

        var unapproved = await dispatcher.SendAsync(grant, sam, Ct);
        ApprovedCalls.Approved[ApprovedCalls.Asked.Single(a => a.Key.Contains("\"kit\"", StringComparison.Ordinal) && a.Key.Contains(role.ToString(), StringComparison.Ordinal)).Value] = true;
        var approved = await dispatcher.SendAsync(grant, sam, Ct);
        var members = await dispatcher.SendAsync(new Levee.Admin.ListMembers(Acme), sam, Ct);
        var invited = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Acme, "gia@example.test", [new TenantOrganizationRole(role)]), sam, Ct);
        var emptyId = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Acme, "gia@example.test", [new TenantOrganizationRole(Guid.Empty)]), sam, Ct);
        var unknown = await dispatcher.SendAsync(new Levee.Admin.InviteMember(Acme, "gia@example.test", [new TenantOrganizationRole(Guid.CreateVersion7())]), sam, Ct);
        var listed = await dispatcher.SendAsync(new Levee.Admin.ListInvitations(Acme), sam, Ct);

        Assert.Equal(LeveeErrors.ApprovalRequired, unapproved.Error?.Code);
        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal<OrganizationRole>([new DeclaredOrganizationRole("reader"), new TenantOrganizationRole(role)], members.Value.Single(m => m.Subject == "kit").Roles);
        Assert.True(invited.IsSuccess, invited.Error?.Message);
        Assert.Equal(LeveeErrors.InvalidInput, emptyId.Error?.Code);
        Assert.Equal(LeveeErrors.RoleUnknown, unknown.Error?.Code);
        Assert.Equal<OrganizationRole>([new TenantOrganizationRole(role)], listed.Value.Single(i => i.Id == invited.Value).Roles);
        Assert.Equal($$"""{"$type":"tenant","id":"{{role}}"}""", System.Text.Json.JsonSerializer.Serialize<OrganizationRole>(new TenantOrganizationRole(role), LeveeJson.Options));
    }
}
