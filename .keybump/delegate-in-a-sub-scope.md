---
bump: minor
---

## Upgrading
- **A client consented at a sub-scope:** nothing to run; `t.Subscopes(...)` is the app's choice. During a rollout a 0.19.1
  replica answers and refreshes a consent a 0.20 replica offered at `acme:live`; a request started on a 0.19.1 replica
  offers the partitions alone.

## Levee.Identity.Host
- **`t.Subscopes("live", "test")`:** a third-party client (an MCP connector) acts at one of a partition's sub-scopes.
  Consent offers each sub-scope beside each partition the member belongs to (`acme`, `acme:live`, `acme:test`), and the
  delegate is held to the one key the member chose, compared exactly: a consent at `acme:live` reaches neither `acme` nor
  `acme:test`, and one in `acme` still reaches none of its sub-scopes. The member's role in the partition grants the
  words, read again on every call; the consent page and Connected apps name a sub-scope by its partition's name,
  `Acme (live)`, where the app names partitions, else by its key ([A sub-scope](docs/sign-in.md#a-sub-scope),
  [the decision](docs/decisions/a-delegate-in-a-sub-scope.md)).

## Levee
- **`Consent.Scope`** is the key a consent acts at: a partition, or one of its sub-scopes where the app offers them.
