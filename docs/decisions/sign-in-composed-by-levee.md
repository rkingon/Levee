---
status: built
release: 0.8.0
from: apps
supersedes: production-sign-in-through-an-identity-provider
---

# Production sign-in the app writes itself: a credential table, tokens hashed by hand, an operation that verifies them

Built: sign-in is composed, not assembled. `AddLeveeIdentity` puts ASP.NET Core Identity (users, hashing and its rehash,
lockout, two-factor, passkeys' storage, external logins) and OpenIddict (the authorization code flow with PKCE, refresh,
client credentials, ending a session, revoking a token) into the Host the same way in every app, and `MapLeveeIdentity`
maps their endpoints. Their tables are two stores of Levee's in the `identity` schema, on a role of their own
(`Postgres:Logins:identity`) that `LeveeIdentitySetup.Grants` holds to them, so no connection of the app's reads a
password's hash. The token's claims are Levee's (`sub`, `levee_caller`, a client's `levee_scope`), and the mapping from them
to the app's principal is generated from the records it marks `[SignedIn]` (LEVEE044). Identity's and OpenIddict's own
managers and stores, held where an operation runs, fail the build (LEVEE043). An external provider stays the app's choice,
its tokens validated by `JwtBearer` and its principal made by a delegate of the app's.

**Why:** [the held decision](production-sign-in-through-an-identity-provider.md) left it to a page: the libraries exist,
so Levee added nothing. Every app then assembled them its own way, and the page couldn't hold the shape: a cookie that
authenticated the operations' endpoint, a tenant claim on the user standing in for membership, an adapter calling
`UserManager` whose writes committed outside the operation's transaction, lockout off because the default page asks for
none. The libraries keep the crypto and the protocol; what every app writes around them (where their tables are and who
reaches them, which scheme an operation's caller is, which claims the token carries, how they become a principal) is the
same in every app, so it's Levee's, as `[Cached]` composes HybridCache.
