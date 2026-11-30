---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# How does a scaffolded web call an operation that needs a signed-in member?

Built: the web holds its user's session and forwards the access token its sign-in saved as a bearer token
(`ForwardCredentials`, `GetTokenAsync("access_token")`), which the Host authenticates and makes the principal from.
Development has a stand-in for each side: a web's `AddLeveeDevelopmentSignIn()` with `/_levee/sign-in` (a subject and a
tenant, no password) and a Host's `AddLeveeDevelopment()` reading the token it saves; each refuses to start outside
Development. `new` and `generate web` write both, a `Member` principal and an `AccessPolicy` granting `member` in the
caller's own tenant.

**Why:** the scaffold forwarded the browser's `Authorization` header, which a browser never sends, so a scaffolded web
could reach only `anyone` operations, and every trial wrote its own development scheme. Forwarding the saved token is
the shape the app's own sign-in takes anyway (OpenID Connect saving its tokens, a Host's `JwtBearer`), so going to
production replaces the two registrations and nothing between them; the stand-in is unsigned, so it's held to
Development by a check at start rather than by a convention.
