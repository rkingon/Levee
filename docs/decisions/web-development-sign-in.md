---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# How does a scaffolded web call an operation that needs a signed-in member?

Built: the web holds its user's session and forwards the access token its sign-in saved as a bearer token
(`ForwardCredentials`, `GetTokenAsync("access_token")`), only for a caller who signed in; the Host authenticates it and
makes the principal from it. Development has a stand-in for each side, and the mechanism is Levee's while the shape of
identity is the app's: a web's `AddLeveeDevelopmentSignIn(fields)` with `/_levee/sign-in` asks for the fields the app
names (no password) and saves a token carrying them; a Host's `AddLeveeDevelopment()` makes each a claim of its name; the
Host's own delegate, the one `MapLeveeOperations` takes, makes the principal from the claims, as it does from the
identity provider's token. Levee names no field: not a tenant, not even a subject. Each side refuses to start outside
Development. `new` and `generate web` write the default as the app's code: the web's fields (`sub` and `tenant`), a
`Member` principal, `Authentication.Principal` reading those claims, and an `AccessPolicy` granting `member` in the
caller's own tenant, each the app's to change or delete. A `--public` web, and every web `new` writes for a Host that
serves no HTTP, has no sign-in at all.

**Why:** the scaffold forwarded the browser's `Authorization` header, which a browser never sends, so a scaffolded web
could reach only `anyone` operations, and every trial wrote its own development scheme. Forwarding the saved token is
the shape the app's own sign-in takes anyway (OpenID Connect saving its tokens, a Host's `JwtBearer` with
`MapInboundClaims = false`), so going to production replaces the two registrations and nothing between them, and the
Host's mapping is the same one in both. The stand-in first read a subject and a tenant, which an app with orgs and
workspaces, several tenants per user, or none doesn't have: a shape Levee held would be a second identity model beside
the app's, so the fields are the app's and Levee carries them. The stand-in is unsigned, so it's held to Development by
a check at start rather than by a convention. A trial's published web, with no identity provider configured yet,
threw on an anonymous `anyone` operation: asking for the saved token with no authentication scheme registered throws,
so `ForwardCredentials` asks only of a caller who signed in.

**Not here:** a field with several values (a user in several tenants, carried as one claim each, as a token's array
is). The form asks one value per field; an app that needs several names a field per value, or reads one it splits, in
its own mapping.
