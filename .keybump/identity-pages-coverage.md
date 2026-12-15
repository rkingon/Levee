---
bump: patch
---

## Levee.Identity.Host
- **A passkey's account registered by a code on the app's own Register page is offered its passkey and goes on:** the
  code's form asks for the offer as Levee's page does, and the app's Passkeys page posts the offer's proof back, so adding
  the passkey goes on to where the person was going.
- **An expired form on the app's own Register page is that page again,** marked expired, its return kept, as Levee's is.
- **`PasskeysState.SignInAgain`:** a registration's offer opened after another account signed in on the browser says so
  (`Error`) and offers only signing in again; `Add` is null and no passkey is listed then.
- **A passkey's options asked by `<PasskeyScript />` with an expired token are answered "This page expired. Reload it and
  try again.",** never a page shown again where the script reads JSON.
- **Removing a login on the Logins page keeps the browser that removed it signed in,** its cookie issued again as a
  password's change does; every other session still ends.
