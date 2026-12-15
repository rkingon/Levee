---
status: built
release: 0.15.0
from: a consumer
---

# A signed-in web's session cookie under a proxy's default header limit

Built: the session's tokens are kept in the web's session store ([a web's session kept behind a
credential](a-webs-session-kept-behind-a-credential.md)), and the browser's cookie is a small credential for it, under a
proxy's default header limit. A web upgraded from 0.14 still receives 0.14's whole cookie (about 10 KB in three chunks)
until its first request deletes it ([a 0.14 session signs in again](a-0-14-session-signs-in-again.md)), so its proxy's
limit stays raised for at least a session's lifetime after the upgrade (a browser left open longer recovers by clearing
the site's cookies): `large_client_header_buffers 4 16k;`, `proxy_buffer_size 16k;` and `proxy_buffers 8 16k;`
([Deploying](../deploying.md#every-replica)).

**Why:** held in 0.12.0 because a slimmer cookie meant a server-side ticket store; the store came for a reason of its own,
a late response that could take a later session away, and the cookie shrank with it.
