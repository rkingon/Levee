using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A context mapping nothing of the app's: the probes read and write Levee's tables through its ports alone.</summary>
internal sealed class TenantRoleDb(DbContextOptions<TenantRoleDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

/// <summary>Grants a person, their delegate and a scope's key by kind, as LEVEE113 credits; the platform's operations to the staff alone.</summary>
[Refuses("access.denied")]
internal sealed class TenantRoleAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Scope.Platform, request.Principal) switch
        {
            (false, Person or Integration or MappedConnector) => null,
            (true, SystemPrincipal { Subject: "staff" }) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>A role as a probe answers it: its id, its name, where it's homed, and its words.</summary>
public sealed record RoleSeen(Guid Id, string Name, ScopeLevel Level, string Access);

/// <summary>The probes' roles on their wire: a tenant's by its id, a declared one by its name.</summary>
internal static class TenantRoleText
{
    public static MembershipRole[] Parse(IEnumerable<string> roles) =>
        [.. roles.Select(r => Guid.TryParse(r, out var id) ? new TenantRole(id) : (MembershipRole)r)];

    public static IReadOnlyList<RoleSeen> Seen(IEnumerable<TenantRoleDefinition> roles) =>
        [.. roles.Select(r => new RoleSeen(r.Role.Id, r.Name, r.Level, string.Join(",", r.Access.Order(StringComparer.Ordinal))))];
}

[Operation("tenant_roles.list", "member.read")]
public sealed record ListRoles(string Place) : IOperation<IReadOnlyList<RoleSeen>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class ListRolesHandler(ITenantRoles roles) : IOperationHandler<ListRoles, IReadOnlyList<RoleSeen>>
{
    public async Task<Result<IReadOnlyList<RoleSeen>>> HandleAsync(ListRoles operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<RoleSeen>>.Success(TenantRoleText.Seen(await roles.ListAsync(ct)));
}

[Operation("tenant_roles.org_list", "member.read", Level = ScopeLevel.Parent)]
public sealed record ListOrgRoles(string Organization) : IOperation<IReadOnlyList<RoleSeen>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ListOrgRolesHandler(ITenantRoles roles) : IOperationHandler<ListOrgRoles, IReadOnlyList<RoleSeen>>
{
    public async Task<Result<IReadOnlyList<RoleSeen>>> HandleAsync(ListOrgRoles operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<RoleSeen>>.Success(TenantRoleText.Seen(await roles.ListAsync(ct)));
}

[Operation("tenant_roles.platform_list", "role.staff", Platform = true)]
public sealed record PlatformListRoles(string Organization) : IOperation<IReadOnlyList<RoleSeen>>;

internal sealed class PlatformListRolesHandler(ITenantRoles roles) : IOperationHandler<PlatformListRoles, IReadOnlyList<RoleSeen>>
{
    public async Task<Result<IReadOnlyList<RoleSeen>>> HandleAsync(PlatformListRoles operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<RoleSeen>>.Success(TenantRoleText.Seen(await roles.ListAsync(operation.Organization, ct)));
}

[Operation("tenant_roles.define", "role.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DefineRole(string Place, string Name, IReadOnlyList<string> Access) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class DefineRoleHandler(ITenantRoles roles) : IOperationHandler<DefineRole, Guid>
{
    public async Task<Result<Guid>> HandleAsync(DefineRole operation, OperationContext context, CancellationToken ct)
    {
        var defined = await roles.DefineAsync(operation.Name, operation.Access, ct);
        return defined.IsSuccess ? defined.Value.Id : defined.Error;
    }
}

[Operation("tenant_roles.org_define", "role.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DefineOrgRole(string Organization, string Name, IReadOnlyList<string> Access) : IOperation<Guid>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class DefineOrgRoleHandler(ITenantRoles roles) : IOperationHandler<DefineOrgRole, Guid>
{
    public async Task<Result<Guid>> HandleAsync(DefineOrgRole operation, OperationContext context, CancellationToken ct)
    {
        var defined = await roles.DefineAsync(operation.Name, operation.Access, ct);
        return defined.IsSuccess ? defined.Value.Id : defined.Error;
    }
}

[Operation("tenant_roles.edit", "role.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditRole(string Place, Guid Role, string Name, IReadOnlyList<string> Access) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class EditRoleHandler(ITenantRoles roles) : IOperationHandler<EditRole, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EditRole operation, OperationContext context, CancellationToken ct) =>
        await roles.EditAsync(new TenantRole(operation.Role), operation.Name, operation.Access, ct);
}

[Operation("tenant_roles.org_edit", "role.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EditOrgRole(string Organization, Guid Role, string Name, IReadOnlyList<string> Access) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class EditOrgRoleHandler(ITenantRoles roles) : IOperationHandler<EditOrgRole, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EditOrgRole operation, OperationContext context, CancellationToken ct) =>
        await roles.EditAsync(new TenantRole(operation.Role), operation.Name, operation.Access, ct);
}

[Operation("tenant_roles.delete", "role.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DeleteRole(string Place, Guid Role) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class DeleteRoleHandler(ITenantRoles roles) : IOperationHandler<DeleteRole, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteRole operation, OperationContext context, CancellationToken ct) =>
        await roles.DeleteAsync(new TenantRole(operation.Role), ct);
}

[Operation("tenant_roles.org_delete", "role.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DeleteOrgRole(string Organization, Guid Role) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class DeleteOrgRoleHandler(ITenantRoles roles) : IOperationHandler<DeleteOrgRole, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteOrgRole operation, OperationContext context, CancellationToken ct) =>
        await roles.DeleteAsync(new TenantRole(operation.Role), ct);
}

[Operation("tenant_roles.grant", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantRoles(string Place, string Subject, IReadOnlyList<string> Roles) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class GrantRolesHandler(IMemberships memberships) : IOperationHandler<GrantRoles, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantRoles operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, TenantRoleText.Parse(operation.Roles), ct);
        return Unit.Value;
    }
}

[Operation("tenant_roles.org_grant", "member.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantOrgRoles(string Organization, string Subject, IReadOnlyList<string> Roles) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class GrantOrgRolesHandler(IMemberships memberships) : IOperationHandler<GrantOrgRoles, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantOrgRoles operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, TenantRoleText.Parse(operation.Roles), ct);
        return Unit.Value;
    }
}

[Operation("tenant_roles.platform_grant", "role.staff", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformGrantRoles(string Organization, string Subject, IReadOnlyList<string> Roles) : IOperation<Unit>;

internal sealed class PlatformGrantRolesHandler(IMemberships memberships) : IOperationHandler<PlatformGrantRoles, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformGrantRoles operation, OperationContext context, CancellationToken ct) =>
        await memberships.GrantAsync(operation.Organization, operation.Subject, TenantRoleText.Parse(operation.Roles), ct);
}

[Operation("tenant_roles.found", "role.staff", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record FoundOrg(string Organization, string Owner) : IOperation<Unit>;

internal sealed class FoundOrgHandler(IMemberships memberships) : IOperationHandler<FoundOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FoundOrg operation, OperationContext context, CancellationToken ct)
    {
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}

[Operation("tenant_roles.end", "role.staff", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndOrg(string Organization) : IOperation<Unit>;

internal sealed class EndOrgHandler(IMemberships memberships) : IOperationHandler<EndOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndOrg operation, OperationContext context, CancellationToken ct) =>
        await memberships.EndParentAsync(operation.Organization, ct);
}

/// <summary>A place's members, each "subject:roles" in the order Levee shows them.</summary>
[Operation("tenant_roles.members", "member.read")]
public sealed record PlaceMembers(string Place) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class PlaceMembersHandler(IMemberships memberships) : IOperationHandler<PlaceMembers, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlaceMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await memberships.ListAsync(ct)).Select(m => $"{m.Subject}:{string.Join(",", m.Roles)}")]);
}

/// <summary>Reads leads, answering the caller's roles here.</summary>
[Operation("tenant_roles.leads", "leads.read")]
public sealed record ReadLeads(string Place) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class ReadLeadsHandler : IOperationHandler<ReadLeads, string>
{
    public Task<Result<string>> HandleAsync(ReadLeads operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(string.Join(",", context.Roles));
}

[Operation("tenant_roles.assign", "leads.assign", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AssignLeads(string Place) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class AssignLeadsHandler : IOperationHandler<AssignLeads, Unit>
{
    public Task<Result<Unit>> HandleAsync(AssignLeads operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

[Operation("tenant_roles.export", "leads.export")]
public sealed record ExportLeads(string Place) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class ExportLeadsHandler : IOperationHandler<ExportLeads, Unit>
{
    public Task<Result<Unit>> HandleAsync(ExportLeads operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

[Operation("tenant_roles.invite", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InviteRoles(string Place, string Address, IReadOnlyList<string> Roles) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class InviteRolesHandler(IInvitations invitations) : IOperationHandler<InviteRoles, Guid>
{
    public async Task<Result<Guid>> HandleAsync(InviteRoles operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, TenantRoleText.Parse(operation.Roles), context.Now.AddDays(1), ct);
        return invited.IsSuccess ? invited.Value.Id : invited.Error;
    }
}

/// <summary>A place's invitations, each "address:roles:state".</summary>
[Operation("tenant_roles.invitations", "member.read")]
public sealed record PlaceInvitations(string Place) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class PlaceInvitationsHandler(IInvitations invitations) : IOperationHandler<PlaceInvitations, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(PlaceInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await invitations.ListAsync(ct)).Select(i => $"{i.Address}:{string.Join(",", i.Roles)}:{i.State}")]);
}

[Operation("tenant_roles.revoke_invitation", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeRoleInvitation(string Place, Guid Invitation) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class RevokeRoleInvitationHandler(IInvitations invitations) : IOperationHandler<RevokeRoleInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeRoleInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.RevokeAsync(operation.Invitation, ct);
}

/// <summary>The invitee's joining write, answering the roles it joined with.</summary>
[Operation("tenant_roles.accept", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptRoles(string Place) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class AcceptRolesHandler : IOperationHandler<AcceptRoles, string>
{
    public Task<Result<string>> HandleAsync(AcceptRoles operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(string.Join(",", context.Roles));
}

/// <summary>A joining write that asks to define a role: refused, since accepting joins and does nothing else.</summary>
[Operation("tenant_roles.accept_defining", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptDefining(string Place) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class AcceptDefiningHandler(ITenantRoles roles) : IOperationHandler<AcceptDefining, string>
{
    public Task<Result<string>> HandleAsync(AcceptDefining operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => roles.DefineAsync("sneaky", ["leads.read"], ct));
}

/// <summary>The roles here, asked from a kept read: refused, since an organization's edit reaches every partition under it.</summary>
[Operation("tenant_roles.cached_list", "member.read")]
[Cached(Seconds = 60)]
public sealed record CachedListRoles(string Place) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class CachedListRolesHandler(ITenantRoles roles) : IOperationHandler<CachedListRoles, string>
{
    public Task<Result<string>> HandleAsync(CachedListRoles operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => roles.ListAsync(ct));
}

/// <summary>What the caller may do here, in one order: what a page hides its buttons by. Null where nothing limits the caller.</summary>
[Operation("tenant_roles.my_access", "member.read")]
public sealed record MyAccess(string Place) : IOperation<IReadOnlyList<string>?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Place;
}

internal sealed class MyAccessHandler : IOperationHandler<MyAccess, IReadOnlyList<string>?>
{
    public Task<Result<IReadOnlyList<string>?>> HandleAsync(MyAccess operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string>?>.Success(context.Access?.Order(StringComparer.Ordinal).ToList()));
}

/// <summary>What the caller may do at an organization's level.</summary>
[Operation("tenant_roles.my_org_access", "member.read", Level = ScopeLevel.Parent)]
public sealed record MyOrgAccess(string Organization) : IOperation<IReadOnlyList<string>?>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class MyOrgAccessHandler : IOperationHandler<MyOrgAccess, IReadOnlyList<string>?>
{
    public Task<Result<IReadOnlyList<string>?>> HandleAsync(MyOrgAccess operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string>?>.Success(context.Access?.Order(StringComparer.Ordinal).ToList()));
}
