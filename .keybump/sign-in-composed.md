---
bump: minor
---

## Upgrading
- **An app that wired ASP.NET Core Identity and OpenIddict itself** moves to `AddLeveeIdentity`: its tables into the
  `identity` schema, Levee's initial migrations recorded as applied, its principals marked `[SignedIn]`
  ([adopting an existing installation](docs/sign-in.md#adopting-an-existing-installation)). An adapter that called
  `UserManager` (as the sign-in guide had it) fails the build (LEVEE043): adding someone to a tenant is `IMemberships`.

## Levee.Identity
- **Sign-in composed, not assembled:** `builder.Services.AddLeveeIdentity(configuration, environment)` and
  `app.MapLeveeIdentity()` compose ASP.NET Core Identity (users, hashing and rehash, lockout on, every wrong password
  counted, two-factor, passkeys' storage, external logins) and OpenIddict (authorization code with PKCE, refresh, client
  credentials, end session, revocation) the same way in every app, their tables two stores of Levee's in the `identity`
  schema on a role of their own (`Postgres:Logins:identity`); an operation's caller is the bearer token, never a cookie
  ([Sign-in](docs/sign-in.md)).
- **`LeveeIdentitySetup`:** the Tool's owner work every deploy: the libraries' migrations as Levee ships them, the identity
  role's grants (its schema alone), and the clients: a web, a tenant's server bound to one scope key, the platform's own.

## Levee
- **`[SignedIn(Caller.Person | Client | Platform)]`** on the app's principal records: the mapping from a token's claims
  (`LeveeClaims`) to them is generated, `LeveeSignIn.Principal(user)`, and a token it can't map is no one's.

## Levee.Analyzers
- **[LEVEE043](docs/rules.md#levee043-sign-in-is-the-hosts):** Identity's and OpenIddict's managers and stores, held where an
  operation runs, fail the build.
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes):** a
  `[SignedIn]` record of the wrong shape, two of a kind, or outside where the app composes.
- **LEVEE018** holds `LeveeIdentitySetup` to a Tool, as `LeveeOwner` is.

## Levee.Cli
- **`dotnet levee dev` makes sign-in's role** for a Host that references Levee.Identity
  (`Postgres:Logins:identity:Username`, `identity` where none names one), gives it and the Tool its login, and grants it
  the store unless the Tool does.

## Docs
- **[Sign-in](docs/sign-in.md)** rewritten around Levee.Identity, an external provider kept as the other choice
  ([built](docs/decisions/sign-in-composed-by-levee.md),
  [client credentials](docs/decisions/client-credentials-through-the-identity-provider.md)).
