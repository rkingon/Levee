---
status: built
release: 0.11.0
from: a consumer
---

# A fragment sent as no one while a session exists

Built: a fragment is held by the web's sign-in as a page is. With a session it's sent as the signed-in caller, fetched
or pushed over a live page's stream; a session that ends sends the browser to sign in again and back to its page, as a
page's own request does; with none it's sent as no one, as an anonymous page is ([Webs](../web.md#signing-in)).

- **A session that ends on a fragment's request** (its refresh refused, its lifetime over, its cookie no longer holding,
  no access token in it) is answered 401 with `HX-Redirect` to `/_levee/sign-in?returnUrl=<the page>`, which
  `MapLeveeSignIn` maps: the provider's sign-in, then back. A live page's stream opened on one is answered
  `levee:sign-in`; its recheck is answered 401 saying where, so the browser goes whichever replica it lands on.
- **A push carries a token that holds.** The stream ends once its session's token is due a refresh, and the browser opens
  it again, its request refreshing the session; nothing is pushed past it, from `LiveEvent.Push` or from `each`.
- **A session with no access token** is ended, never forwarded as no one.

**Why:** a consumer found fragments not held by the web's sign-in as pages are: a signed-in reader shown what an
anonymous one would see. The cause wasn't the fragment's request: a page, a fragment, a stream and a push are made the
same caller and forward the same token. It was how a session's end was answered. A page whose session ended was sent to
sign in again; a fragment's was told to reload with the cookie already cleared, so its page reloaded as no one, and a
live page's stream, challenged where an EventSource can't sign in, reopened as no one and reloaded its page so too. And a
stream kept the token it opened with: past its expiry its pushes were refused and the stream closed for good, where a
page's request would have refreshed it. The stream doesn't refresh it itself: it can't set the browser's cookie, and
redeeming the refresh token behind it would spend the one the cookie holds.
