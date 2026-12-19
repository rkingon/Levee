# Changelog

## 0.19.1 (2026-12-18)

House-cleaning: every leftover from 0.19.0's audit and trial. Clearer errors (a Basic header `connect/challenge` can't read says so); fail-closed defaults and lifecycle constraints on sign-in's challenges, which the Tool adds as every deploy runs it, a 0.19.0 Host running beside it; one live code per address and purpose whatever a replica's clock reads; a visitor counted by one address on every page; typed failures, never exceptions, in the web's first-party sign-in helpers; a refresh token revoked when a sign-in is cancelled before its session holds it; and race tests on real connections for each first-party step ([From 0.19.0 to 0.19.1](docs/deploying.md#from-0190-to-0191)).

**Upgrading:**

- **Sign-in's challenge table holds its lifecycle:** the 0.19.1 Tool's `LeveeIdentitySetup.MigrateAsync`, run as every
  deploy runs it, adds three check constraints to `identity.levee_sign_in_challenges`: its tries never below none
  (`attempts >= 0`), verified only with a code and a verification lifetime past it, redeemed only once verified. Every row
  a 0.19.0 Host writes holds them, so 0.19.0 Hosts keep running beside 0.19.1 ones on the upgraded database
  ([From 0.19.0 to 0.19.1](docs/deploying.md#from-0190-to-0191)).
- **Every Host replica shares the key ring under one application name:** one whose Data Protection application name
  differs can't open a sign-in code another sealed, and answers the right code as wrong, logging nothing (a first-party
  check, since 0.19.0, `invalid_code`) ([Every replica](docs/deploying.md#every-replica)).

### Levee.Identity.Host
- **A Basic header `connect/challenge` can't read says so:** answered `invalid_request` with a description of its own,
  never that the credentials were sent twice ([First-party sign-in](docs/sign-in.md#first-party-sign-in-server-to-server)).
- **`connect/guest/end` and a web session's write read only an identity token:** a token of another type the provider signed
  for the web ends no session.
- **A sign-out recorded with a web session's write is written once:** the app's `SignsOut` is told after the commit without
  the write being repeated.
- **One live code per address and purpose, whatever a replica's clock reads:** a code is stamped after the address's last
  one for the purpose, in its turn, so of the codes issued once every Host runs 0.19.1, the last is the one live, never
  two; and the hour's caps count as of that turn, not from before a wait for it
  ([One-time codes](docs/sign-in.md#one-time-codes)).
- **A visitor is counted by one address everywhere:** the Code, Register and second-factor pages, the device code's tries
  and client registration count an IPv4 address mapped into IPv6 as the IPv4 one, as a first-party send and a guest do.
- **A first-party challenge's verification or a code's redemption left unset proves nothing:** neither outcome's default
  is a success.

### Levee.Web
- **The first-party helpers answer what they can't hold, never throw it:** a code's send or check the provider answers
  200 with a lifetime, time or hourly count missing or out of the clock's range, or with nothing the web can read, is
  `sign_in.unavailable`; so is a send whose flow the web's Data Protection key ring can't seal, which leaves the browser's
  other flows as they were.
- **A first-party sign-in whose request stops before its session is written revokes the tokens it was issued**, under its
  own bound; where the session may hold them after all (its record possibly kept, its cookie never sent), they're left to
  it. A helper passed no token of its own whose request stops answers `sign_in.unavailable`, as before.

### Docs
- **deploying.md, From 0.18.2 to 0.19.0:** a web started beside a 0.18.2 Host signs people in within about 30 seconds of
  the Host's roll, while requests keep coming, where it said a moment later.

### Repository
- **The first-party funnel test asserts the browser became the person** the phone proved, in the sign-in's own request
  and the next, never the guest it was.

## 0.19.0 (2026-12-18)

First-party sign-in, server to server: an app's own pages send a person a code, verify it and sign them in, with no redirect to the provider's pages. The web asks the Host from its server (`SendSignInCodeAsync`, `VerifySignInCodeAsync`, `SignInWithProofAsync`), each step a `Result`, the browser's guest merged and its session written in the same request; the Host holds each challenge to the registered first-party client that began it, counts every guess, and redeems a verification once within ten minutes; a third party's client never reaches it. Sign-in's store adds a challenge table, which the Tool migrates as every deploy runs it, a 0.18.2 Host running beside it. A browser whose person signed out starts its next guest with one action: a failed fragment no longer drops the cookie carrying the guest's reservation, and the guest start that reserves it answers a `307` the browser follows, sending the form again itself ([From 0.18.2 to 0.19.0](docs/deploying.md#from-0182-to-0190)).

**Upgrading:**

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
- **A guest start that reserves its guest's credential answers `307`, not `503`:** where the browser held a session that
  isn't live (after a sign-out, say), `SignInAsGuestAsync`'s `guest.unavailable` answered through `LeveeResults.Failure` or
  a fragment's failure is now a `307` to the same address, `levee_reserved=1` added to its query, which the browser follows
  with the same method and body, and that try makes the guest. An app or test that matched the first answer's `503` sees the
  `307` (an `HttpClient` follows it, re-sending a buffered body); a `fetch` with a streamed body can't follow a 307, so send
  a form's `FormData`. The post runs twice: an endpoint does nothing before the start it wouldn't do again. A try already
  sent again (`levee_reserved` in its query) that still presents no reservation, or one sent before a sign-out that retired
  its reservation, beside the session it was reserved from, is answered `503` as before; one sent again after someone signed in meanwhile is refused
  `antiforgery.invalid`. A proxy in front of the web passes `levee_reserved` through, as any query: dropped, a browser
  whose reservation's cookie didn't come back can be sent round until it gives up, and a try presenting neither the
  reservation nor its session begins a guest afresh ([Every replica](docs/deploying.md#every-replica)). Stated limit: a sign-out sent before the browser held the
  reservation, landing between the guest's move into it and its first write there, leaves that guest signed in; the
  browser's next request is that guest, and signing out again ends it.
- **A fragment's failure keeps the response's cookies:** a post fragment or page fragment whose render fails (`OrFail`, a
  load's failure) used to clear every header before answering; the cookies already set on its response are now kept, as an
  endpoint's failure keeps them (but an antiforgery cookie minted for the form it was rendering), and the answer isn't stored.

### Levee
- **The web's first-party sign-in's codes:** `sign_in.address_invalid`, `sign_in.elsewhere`, `sign_in.code_wrong`,
  `sign_in.code_expired` (a code's tries spent among them: a new code, never a wait), `sign_in.too_many` (the visitor's
  hour's challenges), `sign_in.verification_invalid`, `sign_in.refused`, `sign_in.signed_in`, `sign_in.session_changed`,
  `sign_in.guest_moved`, `sign_in.guest_refused`, `sign_in.unavailable` ([errors](docs/reference/errors.md)).

### Levee.Identity.Host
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

### Levee.Web
- **A web reads the provider's discovery again when an endpoint of Levee.Identity's is missing,** at most every 30 seconds
  (`OpenIdConnectOptions.RefreshInterval`, which `AddLeveeSignIn` now sets, also the wait before an unknown signing key
  asks again): a web started beside a 0.18 Host signs people in from its own pages a moment after the Host is on 0.19,
  with no restart.
- **`SendSignInCodeAsync(address)`, `VerifySignInCodeAsync(code)`, `SignInWithProofAsync(proof)`, and
  `SignInWithCodeAsync(code)` for the last two:** a person signed in from the web's own pages, each step a `Result`,
  never an exception; the browser's guest merged and the web's session written in the same request, a flow redeemed only in
  the browser that sent it and only while its session holds. A first-party session's sign-out goes straight back
  ([Webs](docs/web.md#in-production)).
- **A token rotated mid-page reaches a plain form too:** after `RotateAntiforgery` (a sign-in, or a guest given back,
  mid-page), the runtime put the new token only in htmx's header, so a plain form already on the page posted its old field
  and was refused `antiforgery.invalid`; it now fills the antiforgery field of every form whose every submission is a POST
  to this web, beneath its path base (fields and buttons owned by `form=` included), never a form that can post elsewhere
  or by GET.
- **One action starts a guest after a sign-out:** a funnel whose first answer is a post fragment answered every first answer
  after its person signed out `guest.unavailable`, since the fragment's failure cleared the cookie carrying the credential
  reserved for the guest; it's kept now, and the browser sends the form again itself with it
  ([A guest start the browser sends again](docs/decisions/a-guest-start-the-browser-sends-again.md),
  [Signing in](docs/web.md#in-production)).
- **A `<GuestKey />` inside an `HxForm` writes no second key:** the form posted two `idempotency-key` fields, which a
  guest start refused `guest.key_missing`; the form's own key serves.
- **A first-party code's send that gives the browser its guest back hands the page that guest's token:** a send from a
  browser whose guest its claim alone held (its first form's answer lost) wrote the guest's cookie but left the page's
  antiforgery token the visitor's, so the page's next post was refused `antiforgery.invalid`; the send now rotates it, as a
  guest start does, whatever the send answers. Both hand the page the guest's token too where the guest's session can't
  be refreshed just then, its cookie the browser's all the same; a guest gone for good (past its end, its refresh refused)
  is ended where it's kept and not given back, and the page keeps the visitor's token, a form sent again then starting a
  guest of its own. A sign-in begun from a browser whose held guest's refresh goes unanswered begins none (the session
  unavailable page: try again), since it couldn't carry the guest; a guest's start there answers with the guest held.
- **A guest start presenting a session this replica can't open is never sent again:** read as a retired reservation, as
  one beneath it already was.

### Docs
- **[First-party sign-in, server to server](docs/sign-in.md#first-party-sign-in-server-to-server)**, with the Examples'
  funnel taking a phone and its code in its own pages, and
  [the decision](docs/decisions/a-first-party-web-signs-a-person-in-server-to-server.md) superseding 0.13's for first-party
  clients.
