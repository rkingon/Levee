---
bump: minor
---

## Levee
- **`device.denied` and `device.expired`:** what `LeveeDeviceSignIn` answers a device whose person denied it, or whose code
  expired unanswered ([error codes](docs/reference/errors.md)).

## Levee.Web
- **One refresh per session, however many requests ask at once:** requests presenting the same refresh token share one
  call to the provider and its answer for thirty seconds; a replica refused at the same instant asks once more, which the
  provider's reuse leeway honors. A token is refreshed in the last quarter of its lifetime, at most its last minute
  ([held across requests and replicas](docs/decisions/a-webs-refresh-held-across-requests-and-replicas.md)).
- **A session that ends is never sent on as no one:** a refresh refused twice, or a cookie that no longer holds, answers
  its request as signed out before anything of the app's runs: a page sent to sign in again and back, htmx told to reload
  (401 `unauthenticated`), anything else 401 ([signing in](docs/web.md#signing-in)).
- **`AddLeveeSignIn` takes an http provider in Development**, as `dotnet levee dev` serves the Host, and only there.
- **`User.LeveeCaller()`:** `Caller.Person` or `Caller.Guest` from the web's own cookie, to render a guest's page with no
  call to the platform ([decided](docs/decisions/a-web-tells-a-guest-from-a-person.md)).

## Levee.Identity
- **A refresh token is honored again for thirty seconds after its first use**, so two replicas of a web refreshing one
  session at once both keep it; later, it's a replay that revokes the session
  ([revoking](docs/sign-in.md#revoking-and-whats-immediate)).
- **`levee_caller` in a person's and a guest's identity token**, which a web's cookie keeps.
- **A web's sign-out no longer asks again:** the ID token it sends names who's signing out, for that web, even once the web
  revoked the session first.
- **A device's code guessed past its tries is never looked up:** the page's limit is counted before the provider reads it.

## Levee.Client
- **`LeveeDeviceSignIn`:** a device's side of the device authorization grant: `StartAsync` (the code and the address to
  show), `WaitAsync` (polling as RFC 8628 paces it, to the person's tokens) and `RefreshAsync`, asking for `offline_access`
  ([a device](docs/sign-in.md#a-device)).

## Levee.Testing
- **`LeveeWebSession.CookieAsync(web.Services, accessToken, claims)`:** the cookie a web's `AddLeveeSignIn` would have set,
  for a web's test with no provider; each platform call forwards its token
  ([decided](docs/decisions/a-webs-test-signed-in-as-its-provider-would.md)).

## Levee.Cli
- **`generate web` for a Host that signs people in with Levee.Identity** writes `AddLeveeSignIn` and `MapLeveeSignIn` in
  every environment, and a test signed in with `LeveeWebSession`.

## Docs
- **Webs' signing in:** the callback and signed-out addresses a web is registered with, what an app with a web changes
  when it adds Levee.Identity, and how a web's test signs in ([signing in](docs/web.md#signing-in)).
