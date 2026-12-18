---
status: built
release: 0.18.0
from: a consumer
---

# An operation held to a parent: an organization's own writes

Built: a member writes their organization's own rows from an operation at its level (`Level = ScopeLevel.Parent`, its input
naming the organization, `IParentScopedOperation`), held to what their role there grants. A table is the organization's to
write by its members where its migration says so, `EnableScopeParentWrites(table, "OrganizationId")`: read as
`EnableScopeParentIsolation`'s tables are, by every project under the organization, and written by a member's write at the
organization's level, only its own rows, and by the platform. As the unit of work opens, the database pins the caller to their
membership of the organization the input names (`scope.member`), the organization's turn taken and their membership row held
for share until the write commits, so a demotion or a revoke waits for it, and the dispatcher holds them to their role there
(`scope.role`). The table naming each project's organization (`EnableScopeParents`) may be one of them: a member renames a
project there, and makes, moves or removes none, which stays the platform's
([LEVEE124](../rules.md#levee124-a-parents-level-reads-or-writes-the-parent-its-input-names)).

**Why:** a consumer's member renamed their organization and its projects, rows only the platform wrote, so the member's write
handed a platform write to the system as them, its role read under a lock of the app's own beside Levee's. From inside a
project's write the same hand-off never committed: the project's write holds its mapping row for share until it commits, and
the platform's write of the projects' table took that row for update to map it again, renamed or moved, so it waited on its
own caller for 5 seconds, then failed as `contention`. The mapping is now taken only where a statement changes a project's
organization or key: a rename takes no lock a project's write holds.

How each reason this was held for is met:
- **What's kept under the scope's key.** No spelling of a scope's key is reserved for a parent: the level is data of its own
  wherever a record is durable. The audit's record, its aggregates and its parts keep the organization in a column of their
  own, from the database's pin and never the input, their scope no one's; the organization's members read them at its level,
  and no project nor a caller held to the organization by its credentials does. An idempotency key's request hash carries the
  organization, and a key is replayed only under the organization it was kept under (`idempotency.mismatch` at another). A
  committed event names it (`ProductEvent.Parent`), and an observed one never does. A write at the organization's level keeps
  no billed send, enqueues no job (its invitations' delivery aside), starts no process and claims no key, each refused with its
  fix, so none of them is ever kept under an organization at all. A partition founded later under the organization's own key
  finds nothing of the organization's as its own (`scope.taken` reads the audit by its scope alone).
- **Change signals** stay a partition's: a write at the organization's level raises none (a signal with no scope is heard by
  everyone's watchers).
- **A kept read's coverage**: none is made at a parent's level (LEVEE124), and a write there moves the count every kept read
  of a partition holds (one kept across scopes holds no count, and is filled by the platform).
- **LEVEE113 and the catalog**: an access policy is asked at the organization's level with `Scope.Key` null and
  `Scope.Parent` the organization, and the scaffold's grant reads either; the level is in the catalog, and `diff` reports a
  change of it as breaking (a scope's change).
- **Old and new Hosts.** A table opens to its members' writes in a migration of the app's own, after every Host, worker and
  image it could roll back to runs this release: a member's write is admitted only where the unit of work declares it
  (`levee.parent_write`), which no earlier Host sets, so an earlier Host's membership write at the organization's level writes
  none of its rows. Every table under `EnableScopeParentIsolation` keeps its policies, so an earlier Host proves it as before.

Not taken:
- **Every parent's table opened at once**, `EnableScopeParentIsolation` admitting members' writes: an organization's vendor
  credential would be any member's to write the moment its profile was, and an earlier Host proving the table would refuse it.
- **A partition made, moved or removed at the organization's level**: a project's key would adopt whatever is already kept
  under it (memberships, the audit, jobs), and a member of one organization could reach another's records by naming the key.
  The table's own trigger refuses it to anything but the platform, a cascade from a member's write included.
- **A refusal in Levee of a write to a table not opened to members**: the database's policy is the refusal, as for every
  level; Levee's own policies admit a member's write only on a table opened to it. An app's own policy that admits a
  transaction by `levee_parent()` admits a member's tracked save at the organization's level now, where it was refused before
  it reached the database.
- **The rename handed to the platform from inside a project's write**: it commits now, but the member's authority over the
  organization is their membership there, which a project's write doesn't pin; a member's rename is a write at the
  organization's level.
