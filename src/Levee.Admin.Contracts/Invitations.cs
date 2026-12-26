namespace Levee.Admin;

[LeveeModuleOperation("invitations")]
[Operation("levee.invitations.list", "levee.directory.read", Platform = true,
    Summary = "An organization's invitations, pending and ended, each with who invited and when it expires.")]
public sealed record ListInvitations(string Organization) : IOperation<IReadOnlyList<InvitationListed>>;

/// <param name="State">pending, accepted, declined, revoked or expired.</param>
public sealed record InvitationListed(Guid Id, [property: Personal] string Address, IReadOnlyList<OrganizationRole> Roles, string InvitedBy, DateTimeOffset InvitedAt, DateTimeOffset ExpiresAt,
    string State, DateTimeOffset? EndedAt);

/// <summary>
/// Invites <c>Address</c> to the organization holding <c>Roles</c>, for <c>Days</c> days (1 to 30): its pending invitation to the
/// address refreshed where there is one. An organization with no member is invited its first owner so. Refused where it names
/// no role, and for a role granting a word the caller's connection doesn't hold.
/// </summary>
[LeveeModuleOperation("invitations")]
[Operation("levee.invitations.invite", "levee.directory.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Summary = "Invites an address to an organization holding roles.")]
public sealed record InviteMember(string Organization, [property: Personal] string Address, IReadOnlyList<OrganizationRole> Roles, int Days = 7) : IOperation<Guid>;

/// <summary>Revokes the organization's pending invitation <c>Invitation</c>: false where it isn't one.</summary>
[LeveeModuleOperation("invitations")]
[Operation("levee.invitations.revoke", "levee.directory.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Revokes an organization's pending invitation.")]
public sealed record RevokeInvitation(string Organization, Guid Invitation) : IOperation<bool>;
