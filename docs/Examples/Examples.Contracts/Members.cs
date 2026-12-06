using Levee;

namespace Examples.Contracts;

// begin-snippet: membership-contract
// Adding someone to a tenant, or changing their role: a write in the tenant, by a member whose role grants "owner".
[Operation("members.invite", "owner", Summary = "Makes someone a member of the tenant, with a role.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record InviteMember(string Tenant, string Subject, MemberRole Role) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The tenants the caller belongs to, before it's in any (a switcher): no scope of its own.
[Operation("members.mine", "member", Summary = "The tenants the caller belongs to, and its role in each.", Unscoped = true)]
public sealed record MyTenants : IOperation<IReadOnlyList<MyTenant>>;
// end-snippet

public sealed record MyTenant(string Tenant, string Role);

/// <summary>A tenant member's role, as LeveeOptions.Membership declares each.</summary>
public enum MemberRole
{
    Owner,
    Member,
}
