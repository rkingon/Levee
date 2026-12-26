using Levee;

namespace Examples.Contracts;

// begin-snippet: tenant-founding-contract
// A person's own new tenant: they become its owner as its unit of work opens, in the transaction its first team is formed in.
// The key is the app's to pick; one that has a member, or was ever written in, is taken (scope.taken).
[Operation("tenants.found", "person", Summary = "Founds a tenant, its caller its owner, and forms its first team.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundTenant(string Tenant, string Team) : IOperation<MyTenant>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: invitation-contract
// An owner invites by address, never by an opaque subject they can't know; inviting one again refreshes it. A tenant sends
// at most 50 a day, counted with the invitation's own write.
[Operation("members.invite", "owner", Summary = "Invites an email address or phone number to the tenant, with its roles.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Quota("invitations", By = QuotaBy.Scope, Limit = 50, WindowSeconds = 86400)]
public sealed record InviteMember(string Tenant, [property: Personal] string Address, IReadOnlyList<MemberRole> Roles) : IOperation<TenantInvitation>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The invitee's side, before they're in the tenant: theirs to list and decline in no one's scope, and to accept in the tenant's,
// as the write that makes them a member (scope.uninvited when no invitation to one of their verified addresses is pending;
// invitation.another_address when the one its link named is pending to an address this account doesn't hold).
[Operation("invitations.mine", "person", Summary = "The invitations pending for the caller's verified addresses.", Unscoped = true)]
public sealed record MyInvitations : IOperation<IReadOnlyList<MyInvitation>>;

[Operation("invitations.accept", "person", Summary = "Accepts the invitation to a tenant, joining it with its roles.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptInvitation(string Tenant, Guid? Invitation = null) : IOperation<MyTenant>, IScopedOperation, IAcceptsInvitation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("invitations.decline", "person", Summary = "Declines an invitation.", Unscoped = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record DeclineInvitation(Guid Invitation) : IOperation<bool>;
// end-snippet

[Operation("invitations.list", "owner", Summary = "The tenant's invitations, each with where it is.")]
public sealed record ListInvitations(string Tenant) : IOperation<IReadOnlyList<TenantInvitation>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("invitations.revoke", "owner", Summary = "Revokes a pending invitation.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeInvitation(string Tenant, Guid Invitation) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: invitation-delivery
// An invitation's email: the app's own, enqueued by Levee as a job with the invitation, so it's sent only if the invitation
// commits, as the platform, so it's sent whatever becomes of whoever invited. Its link is the app's invitations page, plain: the
// address it was sent to is what's proved.
[Operation("invitations.send", "invitations", Summary = "Emails an invitation to a tenant.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendInvitationEmail(Guid Invitation, [property: Personal] string To, string Tenant, string Roles, DateTimeOffset Expires, string InvitedBy,
    string SendId)
    : IOperation<Unit>;
// end-snippet

// An organization's invitation, declared apart so a tenant's email is never sent for one; the staff invite to an organization too.
[Operation("invitations.send_to_organization", "invitations", Summary = "Emails an invitation to an organization.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendOrganizationInvitationEmail(Guid Invitation, [property: Personal] string To, string Organization, string Roles, DateTimeOffset Expires,
    string InvitedBy, string SendId)
    : IOperation<Unit>;

public sealed record TenantInvitation(Guid Id, [property: Personal] string Address, IReadOnlyList<string> Roles, DateTimeOffset ExpiresAt, InvitationStatus Status);

public sealed record MyInvitation(Guid Id, string Tenant, IReadOnlyList<string> Roles, DateTimeOffset ExpiresAt);

/// <summary>Where an invitation is.</summary>
public enum InvitationStatus
{
    Pending,
    Accepted,
    Declined,
    Revoked,
    Expired,
}
