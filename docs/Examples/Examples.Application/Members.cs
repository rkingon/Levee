using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: membership-handler
internal sealed class GrantMemberHandler(IMemberships memberships) : IOperationHandler<GrantMember, Unit>
{
    // In the grant's own transaction: the membership commits with it, or not at all.
    public async Task<Result<Unit>> HandleAsync(GrantMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, Roles.Of(operation.Roles), ct);
        return Unit.Value;
    }
}

internal sealed class MyTenantsHandler(IMemberships memberships) : IOperationHandler<MyTenants, IReadOnlyList<MyTenant>>
{
    // Only the caller's own: Levee reads their subject's memberships, never another's.
    public async Task<Result<IReadOnlyList<MyTenant>>> HandleAsync(MyTenants operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyTenant>>.Success([.. (await memberships.MineAsync(ct)).Select(m => new MyTenant(m.Partition, Roles.Named(m.Roles)))]);
}
// end-snippet

// begin-snippet: tenant-roles-handlers
internal sealed class DefineRoleHandler(ITenantRoles roles) : IOperationHandler<DefineRole, Guid>
{
    // Refused for a word the app doesn't let a tenant hand out (access.unassignable) or the caller doesn't hold
    // (access.beyond_issuer), and from a tenant under an organization, whose roles are defined at its level (role.at_parent).
    public async Task<Result<Guid>> HandleAsync(DefineRole operation, OperationContext context, CancellationToken ct) =>
        (await roles.DefineAsync(operation.Name, operation.Access, ct)).Map(r => r.Id);
}

internal sealed class ListRolesHandler(ITenantRoles roles) : IOperationHandler<ListRoles, IReadOnlyList<TenantRoleView>>
{
    public async Task<Result<IReadOnlyList<TenantRoleView>>> HandleAsync(ListRoles operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TenantRoleView>>.Success([.. (await roles.ListAsync(ct))
            .Select(r => new TenantRoleView(r.Role.Id, r.Name, [.. r.Access.Order(StringComparer.Ordinal)], r.Level == ScopeLevel.Parent))]);
}

internal sealed class GrantRolesHandler(IMemberships memberships) : IOperationHandler<GrantRoles, Unit>
{
    // One set, the declared and the tenant's together; a role granting a word the caller doesn't hold is refused.
    public async Task<Result<Unit>> HandleAsync(GrantRoles operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, [.. Roles.Of(operation.Declared), .. operation.Defined.Select(id => new TenantRole(id))], ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: my-access-handler
internal sealed class MyAccessHandler : IOperationHandler<MyAccess, IReadOnlyList<string>?>
{
    // As this call's unit of work found the caller's roles: what their next call here is held to.
    public Task<Result<IReadOnlyList<string>?>> HandleAsync(MyAccess operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string>?>.Success(context.Access?.Order(StringComparer.Ordinal).ToList()));
}
// end-snippet

// begin-snippet: organization-membership-handlers
internal sealed class OrganizationMembersHandler(IMemberships memberships) : IOperationHandler<OrganizationMembers, IReadOnlyList<OrganizationMember>>
{
    // At the organization's level, its members: a project's are listed from the project.
    public async Task<Result<IReadOnlyList<OrganizationMember>>> HandleAsync(OrganizationMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<OrganizationMember>>.Success([.. (await memberships.ListAsync(ct)).Select(m => new OrganizationMember(m.Subject, Roles.Named(m.Roles)))]);
}

internal sealed class GrantOrganizationMemberHandler(IMemberships memberships) : IOperationHandler<GrantOrganizationMember, Unit>
{
    // The same call as a tenant's: at the organization's level, it's the organization's membership.
    public async Task<Result<Unit>> HandleAsync(GrantOrganizationMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, Roles.Of(operation.Roles), ct);
        return Unit.Value;
    }
}

internal sealed class AcceptOrganizationInvitationHandler : IOperationHandler<AcceptOrganizationInvitation, MyTenant>
{
    public Task<Result<MyTenant>> HandleAsync(AcceptOrganizationInvitation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Organization, Roles.Named(context.Roles)));
}

internal sealed class CreateOrganizationHandler(IMemberships memberships) : IOperationHandler<CreateOrganization, Unit>
{
    // Refused where the organization has a member already (scope.taken).
    public async Task<Result<Unit>> HandleAsync(CreateOrganization operation, OperationContext context, CancellationToken ct)
    {
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: organization-administration-handlers
internal sealed class AdminOrganizationMembersHandler(IMemberships memberships) : IOperationHandler<AdminOrganizationMembers, IReadOnlyList<OrganizationMember>>
{
    // The same call a member makes at the organization's level, naming it.
    public async Task<Result<IReadOnlyList<OrganizationMember>>> HandleAsync(AdminOrganizationMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<OrganizationMember>>.Success([.. (await memberships.ListAsync(operation.Organization, ct)).Select(m => new OrganizationMember(m.Subject, Roles.Named(m.Roles)))]);
}

internal sealed class AdminInviteToOrganizationHandler(IInvitations invitations) : IOperationHandler<AdminInviteToOrganization, Guid>
{
    // An organization with no member yet is invited its owner by address: accepting it at the organization's level makes them one.
    public async Task<Result<Guid>> HandleAsync(AdminInviteToOrganization operation, OperationContext context, CancellationToken ct) =>
        (await invitations.InviteAsync(operation.Organization, operation.Address, Roles.Of(operation.Roles), context.Now.AddDays(14), ct)).Map(i => i.Id);
}
// end-snippet

// begin-snippet: membership-roles
/// <summary>The app's roles as its contracts name them, and as LeveeOptions.Membership declares them.</summary>
internal static class Roles
{
    public static IReadOnlyCollection<MembershipRole> Of(IEnumerable<MemberRole> roles) =>
        [.. roles.Select(r => r == MemberRole.Owner ? "owner" : "member")];

    public static IReadOnlyList<string> Named(IEnumerable<MembershipRole> roles) => [.. roles.Select(r => r.ToString())];
}
// end-snippet

// begin-snippet: organization-rename-handler
/// <summary>An organization's own profile, a table its members write at its level (EnableScopeParentWrites).</summary>
[Port]
public interface IOrganizationProfiles
{
    /// <summary>How many of the organization's profiles it renamed: none of another organization's, whatever it names.</summary>
    Task<int> RenameAsync(string organization, string name, CancellationToken ct);

    /// <summary>Removes the organization's profile, from the platform's write that closes it.</summary>
    Task RetireAsync(string organization, CancellationToken ct);
}

internal sealed class RenameOrganizationHandler(IOrganizationProfiles profiles) : IOperationHandler<RenameOrganization, int>
{
    public async Task<Result<int>> HandleAsync(RenameOrganization operation, OperationContext context, CancellationToken ct) =>
        await profiles.RenameAsync(operation.Organization, operation.Name, ct);
}
// end-snippet

// begin-snippet: organization-close-handler
internal sealed class CloseOrganizationHandler(IMemberships memberships, IOrganizationProfiles profiles) : IOperationHandler<CloseOrganization, Unit>
{
    // Levee's first, as a member's write at its level takes the organization's turn before its profile row; refused
    // (scope.parent_held), nothing of either is ended.
    public async Task<Result<Unit>> HandleAsync(CloseOrganization operation, OperationContext context, CancellationToken ct)
    {
        var ended = await memberships.EndParentAsync(operation.Organization, ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        await profiles.RetireAsync(operation.Organization, ct);
        return Unit.Value;
    }
}
// end-snippet
