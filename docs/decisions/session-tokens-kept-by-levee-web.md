---
status: built
release: 0.8.0
from: apps
---

# A web's session that outlives its first access token, and ends when it signs out

Built: `AddAuthentication().AddLeveeSignIn(configuration)` composes a web's cookie over OpenID Connect (code with PKCE,
`offline_access`, the tokens saved; the provider over http in Development alone) and refreshes the access token as the
session goes on: past `Recheck` (five minutes) or in the last quarter of its lifetime, at most its last minute, one
refresh shared by the requests that ask at once ([held across requests and
replicas](a-webs-refresh-held-across-requests-and-replicas.md)), a refused refresh ending the session and its request
answered as signed out. `MapLeveeSignIn()` maps `POST /_levee/sign-out`, antiforgery checked: the refresh token revoked
(Levee.Identity revokes the whole session with it), the cookie cleared, the provider's session ended without asking
again, since the ID token the web sends names who's signing out, for that web, even once its session is revoked. The
Host validates an access token locally ([what's immediate](revoking-and-whats-immediate.md)), so one already sent lives
out its lifetime; the session's refresh is refused at once. Since 0.15 the session's tokens are kept in the web's session
store, the browser's cookie a credential for them, so a response that arrives after a sign-out changes nothing
([a web's session kept behind a credential](a-webs-session-kept-behind-a-credential.md)). `SessionLifetime` is the
session's end from its sign-in, however often it's refreshed.

**Why:** every web wrote the same cookie and OpenID Connect snippet, and none refreshed, so a session died with its first
fifteen-minute token; none revoked, so signing out of the web left the provider's tokens live. A web still decides no one
([a web is a driving adapter](a-web-is-a-driving-adapter.md)): it holds what the provider issued.
