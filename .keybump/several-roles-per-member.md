---
bump: major
---

## Upgrading
- **A member's roles are a set, everywhere:** `IMemberships.GrantAsync(subject, ["<YourRole>"], ct)` and
  `GrantAsync(parent, subject, roles, ct)` replace the member's whole set (none refused: revoke instead);
  `IInvitations.InviteAsync(address, roles, expiresAt, ct)` and `InviteAsync(parent, address, roles, expiresAt, ct)`;
  `LeveeOwner.GrantMembershipAsync(transaction, partition, subject, roles, ct)` and `GrantParentMembershipAsync(...)`.
  `PartitionMember.Role`, `Membership.Role`, `Invitation.Role`, `PendingInvitation.Role` and `InvitationDelivery.Role` are
  each `Roles`, an `IReadOnlySet<MembershipRole>`; `OperationContext.Role` and `ParentRole` are gone, `OperationContext.Roles`
  the member's roles here, their own and their parent's together. A declared role is written as its name
  (`MembershipRole` converts from a string; `role.ToString()` is its name), and an invitation's delivery names the set by
  `invite.RoleNames` (`string.Join(", ", invite.RoleNames)`).
- **Levee's administration's operations carry a list of roles:** `levee.members.list`, `.grant`, `levee.invitations.list`
  and `.invite` send and answer `Roles`, each `{"$type": "declared", "name": "<YourRole>"}` (`DeclaredOrganizationRole`).
- **The upgrade is a deploy of its own, every 0.24 Host and worker stopped first:** a new migration of the app's whose `Up`
  is `migrationBuilder.UpgradeLeveeSchema()`, then the Tool (the migrations, the modules, Levee.Invitations to version 6, the
  grants), then the 0.25 Hosts. A 0.24 process fails every member's call on the upgraded schema, a 0.25 Host refuses to
  start, and the Tool's grants refuse, on one the upgrade didn't reach, so the 0.24 image is no rollback once the migration
  commits ([From 0.24 to 0.25](docs/deploying.md#from-024-to-025)).

## Levee
- **Several roles per member in a place:** a member of a partition, or of a parent, holds a set of roles there, and may do
  what any of them grants, a parent's set reaching each partition under it beside their own; the set is granted whole, the
  top role's last holder kept as before ([A subject in many scopes](docs/security.md#a-subject-in-many-scopes),
  [the decision](docs/decisions/several-roles-per-member.md)).
- **`MembershipRole`, a role whose kind is its type:** `DeclaredRole`, one `LeveeOptions.Membership` declares, by its name;
  a request of a kind Levee doesn't know is refused, and a role named like an id is still the app's declared role.
- **An inviter, a key's issuer and a parent's granter hold what their roles grant together:** an invitation, a credential or
  a membership beyond that is `access.beyond_issuer`, naming the role that grants the word.

## Levee.EntityFrameworkCore
- **Memberships keep their declared roles as a set,** `declared_roles text[]` on `levee_membership` and
  `levee_parent_membership`, each 0.24 row's role its one element; the membership calls take and answer sets. A start on a
  schema the upgrade didn't reach is refused (`RoleSetsNotInstalled`), and so are the Tool's grants.

## Levee.Invitations
- **An invitation holds a set of roles, and accepting takes every one pending to the person:** each pending invitation to
  any of their verified addresses is accepted together, claimed once, and they hold the roles those name together, where
  the highest declared one was taken before; a member already keeps theirs. Schema version 6
  ([An invitation by address](docs/security.md#an-invitation-by-address)).

## Levee.Admin.Contracts
- **`OrganizationRole`:** a role on the wire, `DeclaredOrganizationRole(Name)` its declared case; `MemberListed`,
  `GrantMember`, `InvitationListed` and `InviteMember` carry `Roles`.

## Levee.Analyzers
- **LEVEE041 refuses `context.Roles` read in a shared cached read**, as it refuses `context.Principal`.

## Docs
- **[From 0.24 to 0.25](docs/deploying.md#from-024-to-025):** the upgrade, as a deploy of its own.
