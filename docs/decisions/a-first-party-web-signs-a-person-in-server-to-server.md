---
status: built
release: 0.19.0
from: the maintainer
supersedes: a-webs-guest-made-server-to-server
---

# A first-party app signs a person in from its own pages, server to server, with no redirect to the provider's

Built: a client the Tool registers first-party (`LeveeIdentitySetup.WebClientAsync(..., firstParty: true, ct)`, or
`NativeClientAsync(..., firstParty: true, ct)` for a native app) signs a person in by a code to their address with no page of
the provider's, in three steps each callable alone, every one authenticated against the client's registration as it is now
(a web by its secret, a native app by the Host's `IFirstPartyAttestation` of that very request and its instance):

1. **Send** (`connect/challenge`, `login_hint`): the code goes to the address the app's own page collected, under the
   provider's caps (codes an hour per address and per visitor address, challenges an hour per visitor address at the client,
   only that last answered, 429, as the visitor's own rate), answering the same whether the address has an account, had its
   hour's codes, or the send failed; the client is answered the challenge's `auth_session`.
2. **Verify** (`connect/challenge`, `auth_session` and `code`): the code checked within the challenge's own tries, spent in
   the transaction that marks the challenge verified, and the client answered a verification signed for it: the address
   proved, and nothing else. No account is made and no one is signed in (a wrong guess at a live code counts towards the
   lockout of the account holding the address, as the provider's Code page counts one), so an app verifies a phone in
   onboarding, or before a credit pull, with no account ever existing. It leaves the challenge's row (the address, when it
   was verified), swept a day past its deadlines, the spent code, swept once it's an hour old, and the send's audit where its delivery was dispatched.
3. **Sign in** (the token endpoint's `urn:levee:params:oauth:grant-type:verification`): the verification redeemed once, by
   its client, under the challenge it was verified in, within ten minutes of the verification. Only this step makes an
   account or signs anyone in: it finds the account holding the address or makes it, asks the app's sign-in decision
   (`Decides`, told `FirstParty`), and issues the person's tokens, signed in for this very challenge (`levee_login_here`,
   `auth_time` the verification's) and marked `levee_first_party` through every refresh.

Levee.Web's `SendSignInCodeAsync`, `VerifySignInCodeAsync` and `SignInWithProofAsync` (with `SignInWithCodeAsync` for both
of the last) are the web's side: each answers a `Result`, never an exception. The flow is the browser's (a protected cookie
of the web's per flow, holding the challenge and the session the browser had as the code was sent), so a proof is redeemed
only in the browser that verified it, and only while that session is still the browser's; signing in merges the browser's
guest through the provider's merge (one move per transfer and person, its receipt the app's own claim, never promoted in
place) and writes the web's session in the same request. Signing out ends the session server-to-server, recorded as the
sign-out the person asked for, and goes straight back: there's no session in the browser at the provider. An address an
external login holds (`RoutesAddresses`) answers `redirect_to_web`, and passkeys and external logins stay the provider's
pages: they need the browser there.

**Stated limit:** the web's replicas share one Data Protection key ring, as every web's must
([Every replica](../deploying.md#every-replica)). A session record no key it holds opens is taken as retired, so under
rings of their own a sign-in on a replica that reads the browser's credential but not its session's record can write over
that session, and a sign-out of a guest held by its claim alone, on a replica that opens the claim but not the guest's
record, answers done while another replica can give the guest back; neither is guarded beyond the requirement.

**Why:** a first-party app's onboarding (a funnel's step, its in-app assistant) had to bounce a person across the
provider's pages to create an account or sign in, which is counter to an onboarding that's the app's own. 0.13 held that
"a web posting a person's code or password to the provider is the password grant, which RFC 9700 rules out"; that's
superseded for first-party clients. RFC 9700's objection to the password grant is that it hands a user's credential to a
client the authorization server can't vouch for. The IETF's OAuth 2.0 for First-Party Applications
(`draft-ietf-oauth-first-party-apps`) answers it the way this does: an authorization challenge endpoint only clients the
authorization server registered as its own may call, the steps bound by an `auth_session`, `redirect_to_web` for what only
the browser can finish. Levee keeps the draft's endpoint, its `auth_session`, `redirect_to_web` and `invalid_session`, and
departs where the maintainer's three steps require: verifying answers a verification, not an `authorization_code`, since
proving an address must never sign anyone in, and it's redeemed by an extension grant (RFC 6749 §4.5) at the token
endpoint, since OpenIddict issues codes only at its authorization endpoint. Its discovery names it `levee_challenge_endpoint`,
claiming no conformance. What it costs: phishing resistance now rests on the first-party check and on the app's own
pages. Registration keeps third parties and MCP connectors from using the endpoints (no third party's registration holds
the permission, and every step refuses a client carrying any property, as Levee marks every other kind of client by
its properties and registers a first-party one with none); it can't stop a fraudulent page from
collecting a code a person types, which no human-entered code resists. Passkeys, at the provider, remain the
phishing-resistant way in. The 0.13 decision's guest made server-to-server and its merge's guarantees stand unchanged.
