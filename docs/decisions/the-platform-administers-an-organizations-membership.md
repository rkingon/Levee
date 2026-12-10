---
status: built
release: 0.12.0
from: a consumer
---

# The platform administers an organization's membership: invite by email (a first owner with no account included), grant, revoke and list

Built: a platform operation (`Platform = true`) names the organization, with the calls a member makes at its level:
`IMemberships.ListAsync(parent)`, `GrantAsync(parent, subject, role)`, `RevokeAsync(parent, subject)`, and
`IInvitations.InviteAsync(parent, address, role, expiresAt)`, `RevokeAsync(parent, id)`, `ListAsync(parent)`, beside
`FoundParentAsync(parent, subject)`, the one parent-named call there was. Whoever the access policy lets send it may: the
platform's staff, a back-office client, the system. A member's call and the platform's share their bodies in the database, so
they hold one rule: the organization's turn, `scope.last_owner` (members never left without an owner; an organization with no
member may be granted its owner), an invitation refreshed by address and delivered through `ParentInvitations`, its inviter the
platform's caller. A credential limited to access words grants or invites no role beyond them (`access.beyond_issuer`), so the
grant answers a `Result`. An organization with no member is invited its first owner by address, who accepts at its level
(`Joins = Join.Invited`) as any invitee does.

The database refuses each call outside the platform's transaction, and a change in a read. Levee refuses, as a bug with its
fix, a call from any other operation, and a change sent from inside another operation's handler, whose transaction may hold
the organization's turn until it commits, so the change would wait on it forever. An operation that took the turn this way
sends no write until it commits, a founding or a member's write under the organization included, since its pin would wait on
the membership row the change holds. A write sent from one that founded is as 0.10.0 shipped it.

For the sign-in decision (Levee.Identity's `o.SignIn.Decides`, an unscoped read the identity provider sends as the system): its
handler sends an internal platform read naming the organization it already knows, and answers from that read's
`ListAsync(parent)` calls. The invitations' read leaves every read above it unkept, since an invitation expires with no
write; every change to a membership moves the generation every kept read holds. A subject's memberships and invitations across every organization, without naming one, are the sign-in
decision's own item, not this one.

**Why:** an organization's membership was changed only by its members, at its level, so the platform's staff couldn't add an
owner to one they don't belong to, and an organization whose first owner had no account yet couldn't be given one: founding
needs a subject. The platform names the organization, as it already did to found it.

Not taken:
- **A service of its own** (`IParentAdministration`): one vocabulary for membership, the parent named where the platform calls
  it, as `FoundParentAsync` already was. A call with the wrong arity is refused at its first run, a member's call from the
  platform's operation as outside a partition, the platform's from a member's as outside the platform.
- **The platform at the organization's level** (`Platform = true` with `Level = ScopeLevel.Parent`, reusing the member's calls
  unchanged): it would move the dispatcher's pinning and the parent level's rules, where a call naming the parent changes
  nothing a member's operation does.
- **A start check for an installation from before 0.12.0.** Nothing an app declares says a handler names a parent (the call is
  a service a handler takes, possibly through a wrapper of the app's), so the Host can't know at start that it needs the calls.
  Each call asks instead, every time, never kept: on a schema the owner hasn't upgraded, or whose runtime role an earlier
  release's grants have reset since, it's refused with the fix, upgrade then grants, as 0.10.0's member pin is.

LEVEE004 now refuses the app's SQL calling a parent's membership or invitation functions (`levee_parent_membership_*`,
`levee_parent_invitation_*`) as it did a partition's, past the declared role and top role these calls pass, and in a
`VALUES` as in a query.
