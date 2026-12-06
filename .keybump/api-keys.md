---
bump: minor
---

## Levee
- **`IApiKeys`:** a scope's API keys, issued and revoked in the scope's own write and listed from its reads: bound to the
  full scope key (mode and all), limited to the access words they're issued, answered once and kept as a SHA-256 hash; a
  key is issued only words some operation declares (`access.unknown`) and its issuer holds (`access.beyond_issuer`)
  ([Sign-in](docs/sign-in.md#api-keys), [built](docs/decisions/api-keys-built.md)).

## Levee.EntityFrameworkCore
- **The key table, `levee_api_key`,** made by `LeveeSchema.Create` and `Upgrade`, reached by the app's role through Levee's
  functions alone; a key's last use recorded once an hour at most.

## Levee.AspNetCore
- **`.AddLeveeApiKeys()`** on the Host's authentication: a bearer token shaped as a key (`lvk_...`) is resolved in a
  read-only unit of Levee's own into Levee's claims, so `LeveeSignIn.Principal` makes the app's
  `[SignedIn(Caller.Client)]` record from it. With Levee.Identity, on the builder `AddLeveeIdentity` answers; without it,
  `AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys()`. A stream opened with a key ends once it's revoked.
- **A credential presented that doesn't hold is 401 on every route**, an operation anyone may call included: a key unknown,
  revoked or expired, a token that doesn't verify, never answered as no one
  ([decision](docs/decisions/a-refused-credential-is-no-ones.md)).
