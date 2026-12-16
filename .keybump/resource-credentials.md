---
bump: major
---

## Upgrading
- **Run `LeveeSchema.Modules` as the owner (the Tool's step), then Levee's grants again:** API access's schema is at
  version 2, its keys gaining the holder they're issued for (every key from before holding none). A Host doesn't start on
  version 1 ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). An instance of 0.16 still running against it issues, resolves, lists and revokes keys of a scope's own as before.
- **A test double implementing `IApiKeys` implements `IssueForAsync`** ([deploying](docs/deploying.md#from-016-to-017)).

## Levee
- **A key issued for a resource:** `IApiKeys.IssueForAsync(id, holder, access, expiresAt)` issues a key for one of the
  scope's holders (a source, an agent), its caller then that holder: Postgres keeps it to the holder's rows, and its kept
  reads, idempotency keys, records, jobs and sealed credentials are the holder's. Issued by an operation reaching every
  holder (`Holders = Holders.Any`) or by the holder for itself, any other refused `scope.holder`
  ([a key issued for a resource](docs/decisions/a-key-issued-for-a-resource.md)).
- **`ApiKey.Holder`** on a listed key; **`LeveeClaims.Holder`** (`levee_holder`), the claim a held key authenticates with.

## Levee.ApiAccess
- **A held call manages its own holder's keys alone,** a call holding none the scope's own keys alone, and one reaching every
  holder all of them; a held call issues no key of the scope's own and registers no client, `scope.holder`, and lists,
  revokes and hands over none.

## Levee.EntityFrameworkCore
- **API access's schema, version 2:** `levee_api_key.holder`, and the key functions held to the transaction's holder;
  `LeveeSchema.CredentialLeads` installs it over version 1. 0.16's `levee_api_key_issue` and `levee_api_key_resolve` are kept,
  for keys of a scope's own alone.

## Levee.ApiAccess.Host
- **A key issued for a holder authenticates with `levee_holder`** beside the claims it had; a key of the scope's own exactly as
  before.

## Levee.Analyzers
- **LEVEE044: a client's record may take `string Holder`,** as an `IHeldPrincipal`, its `ScopeKey` and `Holder` the positional
  parameters' own; the generated mapping makes it from a key's holder, `""` for none, and makes no caller of a held key for a
  record that doesn't take one, or for any other kind. An `IHeldPrincipal` record that doesn't take it is refused.
- **LEVEE004 refuses the app's SQL calling `levee_api_key_*` and `levee_registered_client_*`,** and a call to any of Levee's
  guarded functions from an `insert`, `update`, `delete` or `merge` as from a query.

## Docs
- **[A key issued for a resource](docs/sign-in.md#a-key-issued-for-a-resource).**
