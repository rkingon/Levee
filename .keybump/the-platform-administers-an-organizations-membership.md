---
bump: minor
---

## Upgrading
- **The platform's calls naming an organization need this release's schema and grants:** `LeveeSchema.Upgrade`
  (`migrationBuilder.UpgradeLeveeSchema()`), then the runtime role's grants (`LeveeSchema.Grants`, `dotnet levee db grants`).
  Until both have run, or after an earlier release's grants are rerun, each such call is refused with that fix; nothing else
  changes.

## Levee
- **The platform administers an organization's membership by naming it:** from a platform operation (`Platform = true`),
  `IMemberships.ListAsync(parent)`, `GrantAsync(parent, subject, role)`, `RevokeAsync(parent, subject)`, and
  `IInvitations.InviteAsync(parent, address, role, expiresAt)`, `RevokeAsync(parent, id)`, `ListAsync(parent)`, whoever the
  access policy lets send it (staff, a back-office client, the system). The same rules as a member's calls at its level:
  `scope.last_owner`, invitations refreshed by address and delivered through `ParentInvitations`, and
  `access.beyond_issuer` for a role beyond a limited credential's access. An organization with no member is invited its first
  owner by address, who accepts at its level. Refused, with the fix, from any other operation, from a read, and sent from
  inside another operation's handler; a write that made such a change sends no other write until it commits.

## Levee.Analyzers
- **LEVEE004 refuses the app's SQL calling a parent's membership or invitation functions** (`levee_parent_membership_*`,
  `levee_parent_invitation_*`) as it does a partition's, and a Levee function called in a `VALUES` as in a query.

## Docs
- **[Security](docs/security.md#the-platform-administers-an-organization):** the platform's calls naming an organization,
  and its first owner invited by address.
