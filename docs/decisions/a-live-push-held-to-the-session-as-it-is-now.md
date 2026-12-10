---
status: built
release: 0.12.0
from: an audit
---

# A live push held to the session as it is now

Built: a live page's stream pushes with the token it opened with no longer than any other request would use it. Under
`AddLeveeSignIn`, nothing is pushed past the first of `LeveeSignInOptions.Recheck` after the session's last refresh, the
token near its expiry, and the session's end; the stream ends there, and the browser opens it again with a request that
refreshes the session, or is sent to sign in again. A burst whose render crosses that instant sends none of it, whatever
the render answered, and a push rendered in time isn't written once its turn comes past it. A stream is held to it from
the first push it has to send, whether its events are named or its callback makes them, so one that goes idle still ends
when due. A stream opened while the provider couldn't be asked holds while its token does, as any request
does: until that token's expiry. A refresh's answer that leaves the session presenting the refresh token it was asked
with, naming none or the same one back, is shared no longer than `Recheck`: the session asks again with that token once
it's due, and is answered anew rather than handed the answer from a recheck ago, which would end its stream as it opens.
The cookie keeps the instant of its last refresh whole, as the shared answer's expiry and the push deadline count it, so
the session is due exactly when the cache stops handing out that answer.

**Which recheck governs:** `LeveeSignInOptions.Recheck` governs the token a push is rendered with. `LeveeWebOptions.LiveRecheck`
asks only who the browser is signed in as now. Its answer comes from the browser's own request, which may carry a cookie
refreshed since (the same person, another token); it ends the stream when the caller changed, and never extends the push
deadline or hands its token to the stream: the answer can land on another replica of the web, and a token carried from
one request into another's stream is a credential crossing requests. Opening the stream again is what #158 already did
at the token's refresh, and that request refreshes or ends the session in the one place that can set the cookie.

**Why:** 0.11.0's release audit found a live push still using its opening token past the interval: the stream's deadline
counted the token's expiry and the session's end, not `Recheck`, so with a fifteen-minute token and the five-minute
default a push used a token up to fourteen minutes old, where `Recheck` is the longest a session goes on after the
provider ended it. #158 ended a stream at its token's refresh; this closes the window before it.
