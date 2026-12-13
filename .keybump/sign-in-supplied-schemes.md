---
bump: minor
---

## Upgrading
- **The sign-in pages offer only the external schemes added at start, and those a source supplies:** one added to
  ASP.NET's `IAuthenticationSchemeProvider` as the app runs is no longer offered or challenged by Login, Logins or
  ExternalLogin. Its people's logins are kept in three steps, never by supplying its old name, which the source is refused
  (its logins hold it with no issuer bound): add it at start under that name and the issuer its logins were made at,
  called back outside `/signin-external/`, its discovery document refused unless it names that issuer before any endpoint
  or key of it is used (the token endpoint is where its client secret goes), and its tokens held to that issuer by an
  ordinal `IssuerValidator` (`ValidIssuer` alone also takes whatever issuer the provider's discovery names); supply the tenant's provider under a new name, which each person adds on the
  Logins page while signed in by the old; take the old out once each has signed in by the new
  ([A scheme 0.13.1 added as the app ran](docs/sign-in.md#a-scheme-0131-added-as-the-app-ran)).
- **A migration of the Users store, `identity.levee_external_schemes`:** `LeveeIdentitySetup.MigrateAsync` adds it, and
  `LeveeIdentitySetup.Grants(<identity-role>)`, run after it as the Tool runs every deploy, grants it to the identity role
  alone.

## Levee.Identity
- **External logins the app supplies as it runs:** `o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> p) => new ExternalScheme(...))`
  names the app's internal read of one scheme by name, sent as the system wherever sign-in needs that scheme (challenge,
  callback, a login added, the last way in), on any replica and after a restart; the Host makes an OpenID Connect
  `ExternalScheme` (name, display name, issuer, client id) from its answer, called back at `/signin-external/<name>`. A
  third argument names the read of those the Login and Logins pages list; unlisted, one is reached by its name. The start
  counts the source as a scheme offered.
- **A supplied scheme's name is one issuer's for good:** its first login binds it, in `identity.levee_external_schemes`
  (a migration of the Users store), never moved or freed; a name answered by another issuer, or a token naming another,
  signs no one in and counts as no way in.
- **The Login and Logins pages offer the schemes the composition added at start**, never one added to ASP.NET's registry
  later; where a source is declared, adding one as the app runs throws.

## Docs
- **[External logins the app supplies](docs/sign-in.md#external-logins-the-app-supplies):** the read, its answer, listing,
  and what holds a name to its issuer.
