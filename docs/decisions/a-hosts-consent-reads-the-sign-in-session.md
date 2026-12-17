---
status: built
release: 0.17.0
from: a trial
---

# A Host's consent reads the sign-in's session, and checks its form for it

Built: a Host whose people sign in on Levee's pages maps a consent's begin and callback with the session read by
`LeveeIdentitySession.Scheme` and made the app's person by its generated `LeveeSignIn.Principal`
(`LeveeConsent.Begin(op, returnUrl, LeveeIdentitySession.Scheme, LeveeSignIn.Principal)`, the same on `MapLeveeConsent`).
The scheme is Identity's cookie, held as a sign-in is held (its stamp as it is now, not locked out, not a guest's account),
in a person's token's claims, its sign-in's `sid` among them. The begin checks the form's antiforgery token for that
session, never for the default scheme's caller; the page with the form requires the scheme, so the token it renders is the
one checked. A token that doesn't hold begins nothing, is logged (`ConsentFormRefused`), and is answered 400 with the
expired-form text for a form Levee can't show again. The snippets write the return from `PathBase`
([connections](../connections.md#a-users-consent)).

**Why:** the trial's Host had to write the cookie-to-caller mapping by hand (`LeveeSignIn.Principal` reads a token's
claims, which the cookie doesn't carry), then met a bare 400: the begin checked the token against the bearer
scheme's anonymous caller, so a token rendered after sign-in never held, and nothing said why. A scheme name is the
handoff because Levee.Identity.Host doesn't reference Levee.AspNetCore, and it can't be passed to `MapLeveeOperations` as a
caller, so a cookie never authenticates an operation by accident.

**Not taken:**
- A delegate of Identity's that reads the cookie and sets the request's user: it fits `MapLeveeOperations`' caller, where it
  would make cookie-authenticated writes with no antiforgery check, and a side effect is a contract no type states.
- More paths forwarded to the cookie by Identity's policy scheme: it widens where the cookie authenticates.
- The app's sign-in decision (`o.SignIn.Decides`) asked: it decides who signs into a client, and the Host's own route is
  none; the connect operation's access policy decides who connects.
- A redirect back to the form's page with an expired marker: the page is the app's, which reads no such marker.

Built since: the form's page, the begin and the callback are mapped by one call, the begin marked and its token checked for the
session by Levee, and the callback a literal path the begin holds the redirect URI to; `LeveeConsent.Begin` is gone
([a consent mapped by one call](a-consent-mapped-by-one-call.md)).
