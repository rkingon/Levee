---
bump: major
---

## Upgrading
- **A guest grant whose sign-in decision couldn't be answered is 400 `temporarily_unavailable`, where it was 429:** 429
  (with `Retry-After`) now means the address's or device's hour of guests is spent, and nothing else. A native app retries
  both: after `Retry-After` on 429, and soon, with backoff, on a 400 whose `error` is `temporarily_unavailable`; any other
  error is no guest ([Sign-in](docs/sign-in.md#a-native-app)).

## Levee.Web
- **`await HttpContext.SignInAsGuestAsync(ct)`:** a visitor made a guest on the web's own server the first time it needs a
  caller, no redirect and no page, signed in with the web's cookie, and this same request's platform calls carrying its
  token; someone signed in stays who they are, and too many from the visitor's address (`guest.too_many`, 429), a refusal
  (`guest.refused`) or an outage (`guest.unavailable`) is an answer the app shows. Signing in carries its work to the
  person, merged server-to-server before their cookie is written; it has no link back, and its sign-out ends nothing at the
  provider ([the decision](docs/decisions/a-webs-guest-made-server-to-server.md)).
- **`LeveeSignIn.SignOut(returnUrl)`:** an endpoint's result that signs its caller out as `POST /_levee/sign-out` does, the
  provider's session ended too, and sends them on; htmx is answered `HX-Redirect`, and the endpoint is the app's to protect
  ([the decision](docs/decisions/a-web-endpoint-signs-someone-out.md)).
- **`LeveeSignInOptions.SignInPath`:** where Levee sends a browser to sign in (a session's end, a live page's, the failure
  page's fallback), `/_levee/sign-in` unless the app names its own, which `MapLeveeSignIn` maps; a guest's session there
  signs in, carrying what it made ([the decision](docs/decisions/the-apps-sign-in-path.md)).
- **Every hop of a sign-in is a redirect:** the provider answers with the code in the address, never its page that posts
  itself; in Development the correlation and nonce cookies are `SameSite=Lax`, which a browser keeps from `http://localhost`
  ([the decision](docs/decisions/every-sign-in-hop-a-redirect.md)).

## Levee.Identity
- **`LeveeIdentitySetup.WebClientAsync(..., guests: true, ct)`:** a web whose server starts its visitors' guests, counted by
  the visitor's address it names (`levee_address`, one IP however written), and merges one into the person who signs in on
  its session (`connect/guest/merge`), the person signed in for that sign-in (`auth_time`, now in a person's tokens) and
  still able to; a merge decided and not finished is finished by its retry or the sweep, and reported done once it is.
  `identity.levee_guests` gains `web_client` (a migration of the Tool's).
- **A guest grant past its count alone is 429:** an unanswered sign-in decision is `temporarily_unavailable` at 400, as
  OAuth says, so a client tells the visitor's rate from an outage (see Upgrading).
- **A merged guest's account a stop left behind is removed by the sweep**, its row kept until it is.

## Levee
- **`LeveeErrors.GuestsTooMany`, `GuestRefused`, `GuestUnavailable`:** a web's answers to a guest it couldn't make.

## Docs
- **[Guests](docs/sign-in.md#guests) and [Signing in](docs/web.md#signing-in):** the guest made on the web's server is the
  conventional shape, the link the other way; an app's rule about who is signed in sits where the sign-in lands.
