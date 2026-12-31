---
status: built
release: 0.10.0
from: a consumer
---

# Membership on an organization: grant, revoke and invite at the organization, reaching every project under it

Built: a parent (an organization) has members of its own, with the declared roles, in a table of Levee's beside a
partition's. An operation names its organization (`IParentScopedOperation`) and runs at its level
(`Level = ScopeLevel.Parent`); as its unit of work opens, the database pins the caller to their membership of that
organization (`scope.member`) and the dispatcher holds them to what their role there grants (`scope.role`). At that level a
member reads the organization's own rows, and its writes change the organization's memberships and invitations through
`IMemberships` and `IInvitations`, after the organization's turn, never leaving it without a holder of the top role
(`scope.last_owner`). In every project under the organization, a member is held to what their own role there and the
organization's grant together (`context.ParentRole`), the project's mapping row and the organization's membership row held
for share in a write, so a move or a revoke waits for its commit. `MineAsync` lists organizations beside partitions, each
with its `Level`. An invitation to an organization is accepted with the invitee's write at its level (`Join.Invited`), and
delivered through a delivery declared for organizations (`ParentInvitations`). The organization's first owner commits with
the platform's write that makes its row (`IMemberships.FoundParentAsync`).

**Why:** the consumer's organizations held their members in a table of their own and an admission that checked it, and
every project under an organization needed a membership of its own, so an organization's owner was added to each project
by hand, and a project created later had none of them. The roles, the roles and invitations, and inviting someone by
address were already Levee's, held by the database; the organization was the one scope they didn't reach.

How it keeps [a scope at the parent level](a-scope-at-the-parent-level.md)'s reasons:
- **The records a scope keys.** A write at an organization's level changed its memberships and invitations and nothing
  else; since 0.18.0 a member's writes the organization's own rows too, on a table opened to them
  ([a scope at the parent level](a-scope-at-the-parent-level.md)), and still signals, sends, enqueues (Levee's own
  invitation delivery aside) and starts nothing. Its audit is no one's scope, the organization named in a column of its own from the pin;
  its idempotency key's request hash carries the organization. No key a partition's records are kept under is reserved for
  an organization, so none inherits another's.
- **Authority.** The organization is the input's, held by the database to the caller's own membership there, never a
  project's role: owning one project is no authority over its siblings, or over the organization. A credential bound to a
  scope, a guest and the platform reach no organization this way; a caller held to an organization by its credentials
  (`IParentScopedPrincipal`) reads at its level and changes nothing there.
- **Kept reads** aren't made at a parent's level (LEVEE124), and a write's audit moves the generation every kept read
  holds, so no kept answer outlives a role.
- **The level is declared.** An operation that names its organization is declared at its level (LEVEE131), and its level
  is in the catalog.

Not taken:
- **The organization's membership changed from a project's write**: an organization with no project couldn't be managed,
  and the authority would be a project's write's, held to the organization's role apart.
- **The higher of two roles, by declaration order**: roles grant arbitrary sets of access words, so one project's role
  and an organization's are added together, never one replacing the other.
- **A person founding an organization** (`Join.Found` at its level, LEVEE129): its row is the platform's to write.
- **A Tool's bootstrap of an organization's members** (as `LeveeOwner.GrantMembershipAsync` is a partition's): not yet,
  until a consumer moves existing members in.
- **A member's read across all their organizations at once**: [declined](a-members-read-across-every-scope.md).

A third-party client a member consents to in a project is held to what their own role there and the organization's grant
together, as the dispatcher holds the member: the consent page allows a word either grants, and each refresh holds while
either membership does. Since 0.33.0 the page offers the projects the organization's membership reaches beside the member's
own, a project reached through the organization alone among them
([a consent reaching an organization's projects](a-consent-reaching-an-organizations-projects.md)), and, where the Host takes
it, the organization itself, a client then acting in every project under it and at its level, each call held to the member's
membership of it then ([a member connecting a client once to a whole organization](an-organization-wide-connection.md)).
