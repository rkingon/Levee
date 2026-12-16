---
bump: minor
---

## Levee.AspNetCore
- **A Host's consent reads the browser's sign-in by a scheme:** `LeveeConsent.Begin(op, returnUrl, scheme, caller)` and
  `MapLeveeConsent(callback, finish, scheme, caller)` read the session `scheme` authenticates and make the caller with
  `caller` (`LeveeIdentitySession.Scheme`, `LeveeSignIn.Principal`). The begin checks its form's antiforgery token for that
  session, so a token rendered after sign-in holds in a Host whose default scheme is the bearer's
  ([decision](docs/decisions/a-hosts-consent-reads-the-sign-in-session.md)).
- **A consent's begin whose form token doesn't hold says so:** logged (`Levee.Consent`, `ConsentFormRefused`, with the
  reason and the Fix) and answered 400 "This form expired. Go back to the page it was on, reload it, and connect again.",
  never a bare 400.

## Levee.Web
- **A consent's begin whose form token doesn't hold says so,** as a Host's does: logged (`ConsentFormRefused`) and answered
  400 with the same text, never a bare 400.

## Levee.Identity.Host
- **`LeveeIdentitySession.Scheme`:** Identity's cookie, held as a sign-in is (its stamp now, not locked out, not a guest's
  account), in a person's token's claims (`sub`, `levee_caller`, the sign-in's `sid`), for a route of the Host's own: a
  consent's begin and callback, and the page with its form (`RequireAuthorization` naming the scheme).

## Docs
- **Consent in a Host:** the `consent-host` snippet maps the form's page, the begin and the callback by the session's
  scheme; both consent snippets write the return from `PathBase`, so under a mount the browser comes back to its page
  ([connections](docs/connections.md#a-users-consent)).
