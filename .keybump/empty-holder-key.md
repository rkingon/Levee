---
bump: patch
---

## Levee
- **A null or empty `IHeldOperation.HolderKey` names no holder, whoever sends it:** an operation that names a holder only
  where it has one runs as its caller holds elsewhere, where a caller other than the platform was refused `scope.holder`
  before the key was read; the access request the app's policy sees holds no holder for it. A blank key is still refused,
  and so is a consent for a holder (`Holders.Consent`) naming none, its message now with its `Fix:`
  ([A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope)).

## Levee.Analyzers
- **LEVEE215 passes an `IHeldOperation` whose `HolderKey` is always null or empty** (`=> null`, `=> ""`, `string.Empty`,
  `default`), which names no holder, and refuses a consent for a holder whose `HolderKey` is, which names none.
