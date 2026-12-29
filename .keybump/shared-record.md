---
bump: minor
---

## Levee
- **`[SharedRecord]`:** a record (or a choice of them) in a Contracts project that operations of the Contracts projects
  referencing it carry as their own, so an address every module's contracts write is one declaration, one type in
  `catalog.json` and in each generated client, and one mapper to the domain's
  ([guide](docs/value-objects.md#a-record-several-modules-carry), [decision](docs/decisions/a-record-several-contracts-carry.md)).

## Levee.Analyzers
- **LEVEE104 takes a `[SharedRecord]` of another Contracts project,** and judges each where it's declared, carried by an
  operation there or not; every record it carries is marked too. The start check admits the same. A record unmarked, or marked
  outside Contracts, is refused as before.
