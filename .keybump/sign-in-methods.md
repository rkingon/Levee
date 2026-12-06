---
bump: minor
---

## Upgrading
- **`AddLeveeIdentity` signs in people only by the methods it declares:** add `o => o.SignIn.Passwords()` (and whatever
  else the app supports) to keep a password sign-in; with none declared, the provider signs in clients alone. Identity's
  default UI is gone: a page of the app's own at `Areas/Identity/Pages/Account/*.cshtml` overrides Levee's, posting to its
  handlers ([the pages](docs/sign-in.md#the-pages)).

## Levee.Identity
- **Sign-in methods, declared:** `o.SignIn.Passkeys()`, `.EmailCodes(...)`, `.SmsCodes(...)`, `.Passwords(secondFactor)`,
  `.ExternalLogins()`; each composes its pages, handlers and token providers, and an undeclared one has none and stores
  nothing: with passwords undeclared, no password's hash is ever stored or honored
  ([sign-in methods](docs/sign-in.md#sign-in-methods), [decided](docs/decisions/sign-in-methods-declared.md)).
- **Levee's own sign-in pages:** Login (the declared methods, a passkey first), Code, Register, Passkeys, Password,
  ExternalLogin, Logout, Lockout, AccessDenied, sharing `Areas/Identity/Pages/Shared/_LeveeIdentityLayout.cshtml`; antiforgery on every
  form, no account enumeration.
- **A password's second factor:** `Passwords(secondFactor: true)` follows a correct password with a declared code; a
  forgotten password is a code's sign-in and a new password set within ten minutes of it
  ([held: authenticator apps](docs/decisions/authenticator-app-codes-held.md)).
- **A confirmed address names one account:** an address is kept only once a code confirms it, and the database holds one
  account to each.
- **Revoking a session's refresh token revokes the session**, every refresh token under it; a guest's token is refused at
  once once the guest is promoted or merged.
