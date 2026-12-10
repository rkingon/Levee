---
status: held
release: 0.12.0
from: a consumer
---

# A signed-in web's session cookie under a proxy's default header limit

Held: `AddLeveeSignIn` keeps the session's tokens (the ID token, the access token, the refresh token) in the web's cookie,
about 10 KB in three chunks, past the 8 KB a proxy allows a header by default (nginx's `large_client_header_buffers`).
Where a web is deployed, its proxy's limit is raised: `large_client_header_buffers 4 16k;` for the request's cookie,
`proxy_buffer_size 16k;` and `proxy_buffers 8 16k;` for the response's ([Deploying](../deploying.md#every-replica)).

**Why:** the cookie is the session's one store, which is what lets any replica serve it and a sign-out end it with no
state of the web's own ([its decision](session-tokens-kept-by-levee-web.md)). A slimmer one means a server-side ticket
store (a table every replica reads, or a cache) or leaving out a token the session needs: the access token each call
forwards, the refresh token that keeps it going, the ID token a sign-out names. Each is a store or a trade an app would
take on for a limit its proxy sets once.
