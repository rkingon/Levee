---
bump: patch
---

## Upgrading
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

## Levee.Web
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
