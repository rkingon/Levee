---
bump: minor
---

## Upgrading
- **Sign-in's store has a challenge table:** run the 0.19 Tool's `LeveeIdentitySetup.MigrateAsync` and grants, as every
  deploy does, before rolling 0.19 Hosts; an 0.18 Host runs beside it. To sign people in from the app's own pages, the Tool
  registers the web `firstParty: true` and the Host and the web are both on 0.19
  ([From 0.18.2 to 0.19.0](docs/deploying.md#from-0182-to-0190)).
- **`connect/guest/end` answers every Host:** 0.18 answered it 404, unread, wherever guests weren't declared; 0.19
  authenticates a web there on every Host, since it ends a first-party session too, and a session made before the Host
  stopped declaring guests or codes still ends (a web over its own session store asks it as it signs out). A proxy or WAF
  rule that expected 404 there lets it through to the Host.
- **The Host maps `/connect/challenge`** (`LeveeIdentityPaths.Challenge`), for every app: one whose own endpoint has that
  path moves either, `o.Paths.Challenge` for the Host's.

## Levee.Identity.Host
- **A first-party client signs a person in from its own pages, server to server, with no redirect to the provider's:**
  registered `LeveeIdentitySetup.WebClientAsync(..., guests, firstParty: true, ct)` (a native app,
  `NativeClientAsync(..., firstParty: true, ct)`), it sends a code (`connect/challenge`, `login_hint`), checks it for a
  verification of the address that makes no account and signs no one in (`connect/challenge`, `auth_session` and `code`),
  and redeems that verification, once, within ten minutes, for the person's sign-in at the token endpoint
  (`urn:levee:params:oauth:grant-type:verification`): the account found or made, the app's decision asked, the person's
  tokens issued. Every step is authenticated against the client's registration as it is now, a challenge held to the
  registration that began it; a third party's client never reaches one ([First-party sign-in](docs/sign-in.md#first-party-sign-in-server-to-server),
  [the decision](docs/decisions/a-first-party-web-signs-a-person-in-server-to-server.md)).
- **`connect/challenge` takes a web's credentials by HTTP Basic too,** as the token endpoint does, or in the body: one way.
  Its 401 names Basic (`WWW-Authenticate`), so a client that waits to be asked sends them then.
- **`IFirstPartyAttestation`:** a native first-party app's every step attested against the digest of that very request
  (`FirstPartyAttempt.Request`), its instance bound to the challenge; a public client is refused while none is registered.
- **`SignInAttempt.FirstParty`:** the app's decision told a sign-in was a first-party client's own, at the sign-in and at
  every refresh.
- **`LeveeIdentityPaths.Challenge`** (`/connect/challenge`), named in discovery as `levee_challenge_endpoint`.
- **A first-party session's end is a sign-out:** `connect/guest/end` ends a session the web's first-party sign-in made,
  telling the app's `SignsOut`; over Levee.Identity's session store, the web's sign-out records it in the write that clears
  the session.

## Levee.Web
- **A web reads the provider's discovery again when an endpoint of Levee.Identity's is missing,** at most every 30 seconds
  (`OpenIdConnectOptions.RefreshInterval`, which `AddLeveeSignIn` now sets, also the wait before an unknown signing key
  asks again): a web started beside a 0.18 Host signs people in from its own pages a moment after the Host is on 0.19,
  with no restart.
- **`SendSignInCodeAsync(address)`, `VerifySignInCodeAsync(code)`, `SignInWithProofAsync(proof)`, and
  `SignInWithCodeAsync(code)` for the last two:** a person signed in from the web's own pages, each step a `Result`,
  never an exception; the browser's guest merged and the web's session written in the same request, a flow redeemed only in
  the browser that sent it and only while its session holds. A first-party session's sign-out goes straight back
  ([Webs](docs/web.md#in-production)).

## Levee
- **The web's first-party sign-in's codes:** `sign_in.address_invalid`, `sign_in.elsewhere`, `sign_in.code_wrong`,
  `sign_in.code_expired` (a code's tries spent among them: a new code, never a wait), `sign_in.too_many` (the visitor's
  hour's challenges), `sign_in.verification_invalid`, `sign_in.refused`, `sign_in.signed_in`, `sign_in.session_changed`,
  `sign_in.guest_moved`, `sign_in.guest_refused`, `sign_in.unavailable` ([errors](docs/reference/errors.md)).

## Docs
- **[First-party sign-in, server to server](docs/sign-in.md#first-party-sign-in-server-to-server)**, with the Examples'
  funnel taking a phone and its code in its own pages, and
  [the decision](docs/decisions/a-first-party-web-signs-a-person-in-server-to-server.md) superseding 0.13's for first-party
  clients.
