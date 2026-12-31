---
status: built
release: 0.33.0
from: a consumer
---

# A member connecting a client once to a whole organization

Built: where the Host takes it (`o.ThirdPartyClients(t => t.ParentConnections())`), a member's consent page offers each
parent they're a member of (an organization) as a choice of its own, by the name the app's read gives it
(`t.ParentNames(...)`), beside their partitions and never chosen for them over one. Allowed, the client acts as the app's
`[SignedIn(Caller.ParentDelegate)]` record, an `IParentDelegatePrincipal`: the member, in every partition under that parent
and each of its sub-scopes, those made after the consent included, and at the parent's own level, inviting people and
changing roles through `IInvitations` and `IMemberships` there as the member's own call does. Every call is held, in its own
unit of work, to the member's membership of that parent as it is then, the partition's parent as it is then, their roles there
(their own and the parent's together, as for any member) and the words they consented to. Queued work is held the same as it
runs. The member sees it and revokes it on Connected apps like any other connection; revoked, its next call is refused.

**Why:** the consumer's members belong to an organization and to none of its projects, and its projects have sub-scopes. A
connection bound to one partition key served one project at a time, so a member reconnected for every project, and nothing
reached the organization's own work.

How it holds:
- **A kind of its own, never the partition's field.** Its token names its caller `parent_delegate` and its organization in
  `levee_parent`, with no `levee_scope`; its consent keeps the parent in an authorization property of its own
  (`levee_parent`), never the partition's (`levee_scope`). A partition's consent replaces only that partition's, a parent's
  only that parent's, so a project and an organization of the same key are never one consent, and a redemption is honored
  only for the target and kind its consent keeps. On the consent page a parent's radio posts a value sealed to that consent,
  so its key is never in the page, and a parent is granted only from the page that showed it chosen. A Host of 0.32 knows no
  such caller: its mapping makes no one of the token and its token endpoint refuses to redeem it.
- **Member-bound, never a parent's credential.** It isn't an `IParentScopedPrincipal`, which reads at a parent's level by its
  credential alone: at the parent's level it's pinned to the member's membership there, and in a partition the database's pin
  finds the partition's parent and the member's membership of that parent, in the same look, a write holding both rows and
  the partition's mapping for share until it commits. A membership of the partition alone never stands in for the
  parent's; another parent's partition, a partition moved away, and another parent's level are refused (`scope.member`,
  `scope.parent`). No schema change: it holds on an installation that hasn't run 0.33's migration.
- **Its words.** The consent grants of the words asked those the member's roles at the parent grant, the rest shown apart as
  left out; a refresh never grows past what was consented. A grant it makes (a role, an invitation) holds no word the
  connection wasn't consented, and every existing guard holds (`scope.last_owner`, `access.beyond_issuer`). Listing
  (`GET /ops`, MCP's `tools/list`) is at the parent's level by default, every tool it may use somewhere under it, and leaves
  out what it could never run: a join, a stream, every scope's or no one's, a caller-scoped operation. MCP's permission
  challenge asks the consent for a word the member's roles at the parent grant; the call made again is judged whole.
- **Naming a parent.** `t.ParentNames(...)` names the app's internal read at the parent's level, sent by sign-in as a
  `ParentNamer`: held to that one parent and that one read, read-only, its parent's own rows, no partition's; the access
  policy grants it by its type. Only parents the member belongs to are named. A parent the app names none of is said plainly
  ("An organization you belong to"); several unnamed ones aren't offered as a whole at all, since nothing would tell them apart.
- **Queued work.** A job such a client enqueues is an Oxbow kind of its own (`levee_operation_parent`) carrying the parent and
  the client: the queue's guard admits it only from a transaction under that parent's consent, and no other kind from one; a
  worker restores it as the member and holds its run to the parent, the partition's parent and the membership as they are
  when it runs, cancelling it otherwise; its audit names the member and the client. A worker of 0.32 has no worker for the
  kind and never runs it. An operation declaring a discard, or carrying a secret input, isn't enqueued through it, and no
  process is started through it: none would keep the parent. Revoking the consent doesn't cancel work already committed, as
  for a partition's connection.
- **Opt-in.** A Host that doesn't call `t.ParentConnections()` offers no parent, issues and redeems no such token and honors
  none presented to it, whatever its mapping could make; it still lists and revokes such consents. An app changing nothing
  keeps 0.32's behavior, and a partition's connections are untouched.

**Rolling it out:** the migration and the Tool's grants first (the queue's guard learns the kind with the grants), then every
Host that validates, introspects, redeems or revokes tokens and every queue worker on 0.33, then `t.ParentConnections()`. A
Host of 0.32 neither lists nor revokes such a consent on Connected apps, and its introspection would answer one active; a worker
of 0.32 can spend such a job's attempts on its unknown kind and discard it, for staff to retry once workers are upgraded. To
roll a worker back below 0.33, turn it off first and let the queue drain.

Not taken:
- **The organization in the partition field** (`levee_scope`), as one key among a member's choices: a project and an
  organization of the same key would replace each other's consent, and a 0.32 Host would take the organization's token for
  the like-named project's.
- **An `IParentScopedPrincipal` that's a member too:** the database reads a parent's level by that credential alone, skipping
  the membership; a parent-level read would bypass the member's role.
- **Subscriptions, processes and queued discards through it:** none holds a unit of work open, or keeps a parent, as it runs.
- **A confirmation step for invitations and role changes:** whether a client confirms is the app's and its client's.
- **The parent's key on the consent page or Connected apps,** where the app names none: the key is an id, not a name.
