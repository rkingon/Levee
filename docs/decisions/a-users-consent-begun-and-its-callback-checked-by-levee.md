---
status: built
release: 0.17.0
from: the maintainer
supersedes: a-consent-driven-without-a-web
---

# A user's consent begun by Levee, and its callback checked: the front half every app wrote by hand

Built: Levee holds the front half of a user's consent at a vendor, beside the back half it held since 0.11.0
([A user's consent](../connections.md#a-users-consent)):

- **The request is the platform's.** `AuthorizationCodeClient` names the vendor's authorization endpoint (from settings), and
  `AuthorizationCodeOptions` the scope as the vendor spells it and its own parameters (Google's `access_type=offline` and
  `prompt=consent`, Linear's `actor=app`). `AuthorizationCode<TClient>.BeginAsync(connection.Grant)`, from the connect
  operation's handler (a write, gated by its access word), answers `OAuthConsentRequest`: the authorization URL with its
  client, its redirect URI byte for byte as the exchange names it, a `state` and PKCE's `S256` challenge.
- **The attempt lives with the grant.** It's kept in Levee's store (`levee_oauth_attempt`), one per grant, in the connect
  operation's transaction, bound to the member who began it, their scope and holder, the row and its holder, the client
  and redirect URI it named and its end; its verifier is sealed under all of that, the holder's purpose as #294 made it, and
  its `state` is kept as a digest. A later begin, a disconnect or the row's retirement ends it.
- **The finish takes only the attempt and the code.** `FinishAsync(OAuthConsentCallback)`, from the callback's External
  operation, reads the caller's attempt under the caller's cancellation and deadline (nothing spent if it isn't theirs,
  here, as begun, or the caller leaves first; a lookup the store doesn't answer in time is `store.unavailable`, retried
  safely), opens the verifier, and then in
  one commit with the grant held takes the attempt, records the code and takes the consent's turn, the row checked as the
  caller reaches it under that commit; the exchange and what's kept are the back half's. Anything else is
  `provider.consent_unknown`.
- **The browser's side is a mapping**, in a web (`Levee.Web`) or a Host part (`Levee.AspNetCore`, with the browser session's
  caller): `LeveeConsent.Begin` answers a form's POST (antiforgery checked) and sets a protected cookie of the attempt's own,
  named by a digest of its `state` and sent only to the callback's path, so consents begun in two tabs each come back;
  `MapLeveeConsent` compares the callback's `state` with it in constant time, on
  the path the attempt named, before anything is sent, sends the finish, and sends the browser back to a local address as
  the browser reads it ([a return address the browser reads as local](a-return-address-the-browser-reads-as-local.md)).
- **Rules:** an authorization request built by hand (LEVEE250), a PKCE verifier of the app's handed to `ConsentAsync`
  (LEVEE251), an `OAuthConsentCallback` made outside the mapping (LEVEE252).

The app's `Attempt`, `Restart` and `Finish`, its nonce cookie, its protected `state` and its two hand-written routes go.
An app on the old shape keeps running and every grant it consented to keeps working; it no longer builds (LEVEE250,
LEVEE251) until it moves, which the guide shows.

Not taken:

- **The attempt in the browser's `state`** (protected by the web's key ring): the verifier would reach the browser and the
  web, and a holder's attempt couldn't be sealed to its holder.
- **A finish operation of Levee's own**: Levee declares no operations; the app declares the callback's, as it does a sign-in
  code's delivery, so its access word and its audit are the app's.
- **Beginning on a connection not yet saved**: its grant names no row until the operation flushes it; the connect operation
  flushes the connection it makes, and the attempt rolls back with it.
- **Clearing a finish already exchanging when another begins**: the old `Restart` stopped only a callback that hadn't
  finished; one past it stands unless a disconnect or a newer consent fences it, as before.
- **An opaque finish handle in the cookie besides the `state`**: the platform already holds the finish to the caller who
  began it; the cookie is the browser's check, not an authorization.
- **One cookie for every attempt of the browser's** (a list in one value): unbounded, and two tabs' begins would race to
  rewrite it.
- **A finish's spend cancelled with its caller**: a commit already sent may land, leaving a code spent and never
  exchanged; once the attempt is being taken, the spend and the exchange finish on their own bound.
- **The vendor's `iss` (RFC 9207)**: no issuer is registered to compare it with; a provider's callback path is its own,
  refused at start where two share one.
- **PKCE optional**: a vendor that doesn't read the challenge ignores it.

Not yet:

- **A tenant bringing its own OAuth app** (its own client id and secret in place of the deployment's): every consent
  uses the deployment's client.
- **An organization's grant shared by every project under it**: grants are refused on a parent-isolated root, as before.

**Why:** every app that connects a user's or a tenant's account at a vendor wrote the same forty lines of PKCE, protected
`state`, nonce cookie and callback, and an attempt on its aggregate, each a place where a missed check lets another
browser's or another member's callback finish a consent, or a verifier leak. It's the shape every app converges on, and its
security is in details no app should write again.

Built since: the form's page, the begin and the callback are mapped by one call, the begin marked and its token checked for the
session by Levee, and the callback a literal path the begin holds the redirect URI to; `LeveeConsent.Begin` is gone
([a consent mapped by one call](a-consent-mapped-by-one-call.md)).
