using Levee;

namespace Examples.Contracts;

// begin-snippet: membership-contract
// Setting a member's roles, the whole set: a write in the tenant, by a member one of whose roles grants "owner". Someone new is
// invited by address.
[Operation("members.grant", "owner", Summary = "Sets a member's roles in the tenant.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record GrantMember(string Tenant, string Subject, IReadOnlyList<MemberRole> Roles) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The tenants the caller belongs to, before it's in any (a switcher): no scope of its own.
[Operation("members.mine", "member", Summary = "The tenants the caller belongs to, and its roles in each.", Unscoped = true)]
public sealed record MyTenants : IOperation<IReadOnlyList<MyTenant>>;
// end-snippet

public sealed record MyTenant(string Tenant, IReadOnlyList<string> Roles);

/// <summary>A tenant member's role, as LeveeOptions.Membership declares each.</summary>
public enum MemberRole
{
    Owner,
    Member,
}

// begin-snippet: tenant-roles-contract
// A role the tenant defines for its own people: a name and the access words it grants, of those the app lets a tenant hand out.
// Defined at the organization over the tenant where it has one (from its level), else at the tenant.
// begin-snippet: hands-out-access
// The words it hands out marked: a connected app calling it without one is asked to come back with it consented.
[Operation("roles.define", "owner", Summary = "Defines a role of the tenant's own.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DefineRole(string Tenant, string Name, [property: HandsOutAccess] IReadOnlyList<string> Access) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("roles.list", "member", Summary = "The roles that may be granted in the tenant.")]
public sealed record ListRoles(string Tenant) : IOperation<IReadOnlyList<TenantRoleView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// A member's whole set of roles: the app's declared ones and the tenant's own, by id.
[Operation("roles.grant", "owner", Summary = "Sets a member's roles, the app's and the tenant's own.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record GrantRoles(string Tenant, string Subject, IReadOnlyList<MemberRole> Declared, IReadOnlyList<Guid> Defined) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

public sealed record TenantRoleView(Guid Id, string Name, IReadOnlyList<string> Access, bool Organizations);

// begin-snippet: my-access-contract
// What the caller may do in the tenant, for a page hiding the buttons it can't use: the access words it may use there, null
// where nothing limits it. "member" is the word the app grants to ask; every call is still the policy's.
[Operation("access.mine", "member", Summary = "What the caller may do in the tenant.")]
public sealed record MyAccess(string Tenant) : IOperation<IReadOnlyList<string>?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: organization-membership-contract
// An organization's own membership, at its level: its members name it, and the database pins their membership there as each
// operation opens. A role granted here reaches every project under the organization; no project's roles reach the organization.
[Operation("organizations.members", "member", Summary = "The organization's members.", Level = ScopeLevel.Parent)]
public sealed record OrganizationMembers(string Organization) : IOperation<IReadOnlyList<OrganizationMember>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

[Operation("organizations.grant", "owner", Summary = "Sets a member's roles in the organization, and so in every project under it.",
    Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantOrganizationMember(string Organization, string Subject, IReadOnlyList<MemberRole> Roles) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The invitee's write at the organization's level, which makes them its member.
[Operation("organizations.accept", "person", Summary = "Accepts the invitation to an organization, joining it with its roles.", Level = ScopeLevel.Parent,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptOrganizationInvitation(string Organization) : IOperation<MyTenant>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// The platform's write that makes an organization: its first owner commits with it.
[Operation("organizations.create", "system", Summary = "Creates an organization, its first owner with it.", Platform = true, Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CreateOrganization(string Organization, string Owner) : IOperation<Unit>;
// end-snippet

// begin-snippet: organization-rename-contract
// The organization's own row, written by its member at its level: a role of theirs there grants the access, and the database writes
// only the rows of the organization their membership pins.
[Operation("organizations.rename", "owner", Summary = "Renames the organization.", Level = ScopeLevel.Parent, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RenameOrganization(string Organization, string Name) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
// end-snippet

// begin-snippet: organization-administration-contract
// The platform's staff administer an organization by naming it: across every scope, never at its level, so no membership
// of theirs is needed.
[Operation("organizations.admin_members", "platform-admin", Summary = "An organization's members, for the platform's staff.", Platform = true)]
public sealed record AdminOrganizationMembers(string Organization) : IOperation<IReadOnlyList<OrganizationMember>>;

[Operation("organizations.admin_invite", "platform-admin", Summary = "Invites someone to an organization by address, its first owner included.",
    Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AdminInviteToOrganization(string Organization, [property: Personal] string Address, IReadOnlyList<MemberRole> Roles) : IOperation<Guid>;
// end-snippet

// begin-snippet: organization-close-contract
// The platform's write that closes an organization: Levee's rows of it and the app's end together, or neither does.
[Operation("organizations.close", "platform-admin", Summary = "Closes an organization: its members, clients and invitations ended, its profile removed.",
    Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CloseOrganization(string Organization) : IOperation<Unit>;
// end-snippet

public sealed record OrganizationMember(string Subject, IReadOnlyList<string> Roles);
