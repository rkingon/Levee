---
status: built
release: 0.28.0
from: a consumer
---

# A live page that showed a failure once its access token expired

Built: a stream whose access token expired is one to open again, not one refused. The Host's recheck tells a token whose
time ran out from a credential that's gone (revoked, its sign-in ended, its client, grant or connection revoked, an API
key past its expiry): the first ends the stream with `stream.credential_expired`, transient, the second with
`unauthenticated`, as before. Whatever else ended outranks it: a sign-in ended or a membership lost as the token expired
ends the stream for good. A staff connection that refreshes outlives each of its access tokens, so its stream is opened
again until the connection's own deadline. A live page shows nothing: the browser opens its stream again, that request
refreshes the session, and the page is brought up to date, or, over an `IResumableSubscriptionHandler`, goes on from its
position.

Opened again and refused, a live page's stream closes with the refusal (`levee:closed`), where it answered a bare status
the runtime tried again for good, saying nothing. A 401 is tried again until a token the session was refreshed with is
refused too, since the one it signed in with may have run out sooner than the web reckoned: within the sign-in's `Recheck`,
one is.

**Why:** a stream that sends signals or a feed carries no token in what it sends, so a web keeps it open past its token's
refresh, and the Host then ended it as though its caller had signed out, on a session that was fine. Only the Host knows
which it was, and a web from before reads the new code by its kind, so upgrading the Host alone mends it.

Not taken:
- **Ending a stream whose token is held to nothing but its time** (a Tool's client's, another provider's): its expiry was never
  asked after, so it was never shown as a failure either; ending it now would be a new limit on readers that run today.
- **The web ending every stream before its token expires:** a second deadline to agree with the Host's, and a provider slow
  to refresh a short-lived token would have each stream end as it opens.
- **An API key past its expiry, opened again:** nothing refreshes a key, so the next request is refused.
