---
bump: patch
---

## Levee.Mcp
- **A refused credential's `tools/list` is refused `unauthenticated`,** as its calls and `GET /ops` are, where it listed
  what the anonymous caller would see (a revoked or unknown API key, a registered client's token that doesn't verify).

## Docs
- **The roadmap's 0.10.0 section leaves:** each of its items is a built decision
  ([a billed send names its endpoint's origin](docs/decisions/a-billed-send-names-its-endpoints-origin.md),
  [a quota counted by an input's member](docs/decisions/a-quota-counted-by-an-input-member.md),
  [a unit on a list's numeric items](docs/decisions/a-unit-on-a-lists-items.md)). What 0.9.1 slotted into 0.10.0 and it
  didn't take stays held: [`levee new --sign-in`](docs/decisions/levee-new-with-sign-in.md) and
  [a delegate in a sub-scope](docs/decisions/a-delegate-in-a-sub-scope.md).
- **[Kinds of root sharing one id](docs/decisions/a-held-root-named-by-its-entity-type.md) are held:** each kind keys its
  root by a typed id of its own, as [a root's id of its own type](docs/decisions/a-roots-id-of-its-own-type.md) has it.
- **What 0.10.0 left is named in its decisions' "Not yet":** a job a partition's delivery enqueues and the poll hook,
  each not yet held to the partition
  ([its decision](docs/decisions/a-partitions-connection-writing-into-its-subscopes.md)); a table put ahead on the
  search path inside a fill's transaction, and the platform's own OAuth client and a signed rotation sent under a fill
  ([its decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md)).

## Repository
- **0.9.1's installation is an upgrade the suite proves:** its `db schema` and `db grants` in
  `tests/Levee.IntegrationTests/Upgrades/0.9.1/`, upgraded to what 0.10.0 installs.
