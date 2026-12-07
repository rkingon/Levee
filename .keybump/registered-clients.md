---
bump: minor
---

## Levee
- **`IRegisteredClients`: a tenant registers its own server's OAuth client** in its scope's write, as `IApiKeys` issues a
  key: bound to the scope key whole, limited to the access words it's issued and to what its issuer holds (an
  organization's role included), its secret answered once and kept as a SHA-256 hash in `levee_registered_client`.
  `ListAsync` answers each with its `State`: `Pending` until its first token, `Active`, `Revoked`
  ([decision](docs/decisions/oauth-clients-registered-in-a-scopes-write.md)).

## Levee.EntityFrameworkCore
- **`LeveeSchema` keeps the registered clients' table**, reached by the app's role through Levee's functions alone;
  `LeveeSchema.Upgrade` adds it to an earlier installation, and its grants follow once it's there.

## Levee.Identity
- **A registered client takes its token at `connect/token` by client credentials:** its first request that presents its
  secret hands it to the provider, and every token request and every call with one of its tokens reads its row, so a
  client revoked stops at once, at the Host, at introspection and on a stream it opened.
- **`o.SignIn.AdmitsClients(attempt => new <YourAdmission>(attempt.ScopeKey))`:** the app's internal read in the client's
  own scope, asked for every client-credentials token of a scope's client (the Tool's too), so a suspended tenant or a
  mode not served is issued none.
- **A refused bearer is never an anonymous MCP call on a Host without API keys**: `AddLeveeIdentity` registers the
  request's refusal as `AddLeveeApiKeys` did.
- **`LeveeIdentitySetup` refuses to make a client a scope registered its own.**

## Docs
- [Sign-in](docs/sign-in.md#registered-clients) shows a scope's registered clients and their admission, and
  [revoking](docs/sign-in.md#revoking-and-whats-immediate) what's immediate for them.
