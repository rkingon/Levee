---
bump: major
---

## Upgrading
- **A grant names only roles whose every word its granter holds:** `IMemberships.GrantAsync(subject, roles, ct)`, at a
  partition and at a parent's level, is refused `access.beyond_issuer` (thrown as the operation's refusal) for a role
  granting a word the caller doesn't hold, as an invitation already was; a member with a lesser role who granted a greater
  one is refused now. A credential bound to one scope key grants no membership at all.
- **An invitation's delivery names its roles by `invite.RoleNames`:** a tenant's role in `invite.Roles` is an id; map
  `string.Join(", ", invite.RoleNames)` into the email.
- **Levee's administration's operations carry a tenant's role too:** `Roles` on `levee.members.list`, `.grant`,
  `levee.invitations.list` and `.invite` may hold `{"$type": "tenant", "id": "<role id>"}` (`TenantOrganizationRole`); a
  client reading them accepts the case.

## Levee
- **Roles a tenant defines:** a name and the access words it grants, kept as data at its home (the organization over a
  partition, else the partition), fixed there once defined, and held by members by id beside the declared roles
  (`TenantRole`). `ITenantRoles` defines, edits, removes and lists them from the owning level's write; the app says which
  words a tenant may hand out (`o.Membership(m => m...Assignable(...))`); no one defines, edits, removes or assigns one
  granting a word they don't hold; what it grants is read as each call opens, so an edit holds from the next
  ([Roles a tenant defines](docs/security.md#roles-a-tenant-defines), [the decision](docs/decisions/roles-a-tenant-defines.md)).
- **`role.unknown`, `role.taken`, `role.held`, `role.at_parent` and `access.unassignable`:** the refusals of a tenant's role
  not defined where it's asked, named twice at its home, removed while held or invited, defined from a partition under an
  organization, or granting a word the app doesn't let a tenant hand out.
- **`InvitationDelivery.RoleNames`:** each of an invitation's roles by name, a tenant's as it was named when invited.

## Levee.EntityFrameworkCore
- **`levee_tenant_role`, and `tenant_roles uuid[]` beside `declared_roles`** on `levee_membership` and
  `levee_parent_membership`: a member's pin reads what their tenant roles grant in the same look, holding them from change
  in a write; an organization ended takes its roles with it.

## Levee.Invitations
- **An invitation carries a tenant's roles:** accepting grants them, and one naming a role that grants there no longer
  (its tenant left the organization that defined it) is refused and stays pending.

## Levee.Admin.Contracts
- **`TenantOrganizationRole(Id)`:** a tenant's role on the wire, beside `DeclaredOrganizationRole`.

## Levee.Analyzers
- **LEVEE004 refuses the app's SQL calling a tenant's role's functions** (`levee_tenant_role_*`): they're `ITenantRoles`'
  alone.
