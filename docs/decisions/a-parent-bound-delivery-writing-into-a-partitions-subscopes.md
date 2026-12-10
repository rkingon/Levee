---
status: built
release: 0.12.0
from: a consumer
---

# A parent-bound delivery writing into a partition's subscopes

Built, as it already held: a connection bound under a parent (an organization's line) writes into any of its partitions'
scopes, the partition's own key or a subscope (`WorkScope.Partitioned(project, "live")`), through the real delivery path,
and a partition of another parent is refused `scope.parent` where the unit of work pins the parent. The dispatcher admits a
scoped key for a parent-bound caller and the inbox's writer checks the pinned parent, so no schema changed; a test now
holds both, the mirror of [a partition's connection writing into its subscopes](a-partitions-connection-writing-into-its-subscopes.md).

**Why:** a consumer's organization-level texting line routes each text into a project's live mode; nothing said whether a
subscope was the project's, so the shape was asked for rather than written.
