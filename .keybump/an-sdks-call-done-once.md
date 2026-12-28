---
bump: minor
---

## Levee.Http
- **An SDK's call done once:** `ProviderClient<T>.SendAsync(call, sendId, landed, ct)` makes an `Acts.Once` action's call through
  its vendor's SDK, under Levee's marker, with the read that says whether an earlier send landed; for a vendor that takes no
  idempotency key and is reached by its SDK (Amazon SES). It was refused before
  ([guide](docs/providers.md#a-vendor-reached-by-its-sdk), [decision](docs/decisions/an-sdks-call-done-once.md)).
- **A 429 leaves an `Acts.Once` send unsent,** unless its request had no body or `Expect: 100-continue`: a later run sends it, where before it ran the landed read, and one answering
  `Unknown` ended it as `effect.may_have_acted`.
- **An `Acts.Once` action that answers `Unit` answers done once its marker landed, where its read answers `Unknown`:** it was
  `provider.unexpected_response`. Its marker lands only where its own read or SDK took the 2xx: one either made a failure of
  stays pending.

## Levee.Analyzers
- **LEVEE023 allows an `Acts.Once` SDK call made with its landed read,** and refuses one made without it.
