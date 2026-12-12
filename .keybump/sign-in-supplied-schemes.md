---
bump: minor
---

## Upgrading
- **The sign-in pages offer only the external schemes added at start, and those a source supplies:** one added to
  ASP.NET's `IAuthenticationSchemeProvider` as the app runs is no longer offered or challenged by Login, Logins or
  ExternalLogin. Supply it instead, `o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> p) => new ExternalScheme(...))`.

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
