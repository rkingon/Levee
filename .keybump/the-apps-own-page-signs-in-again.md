---
bump: minor
---

## Levee.Web
- **`LeveeWebPaths.SignInAgain`, the app's own sign-in page:** named (`AddLeveeWeb(o => o.Paths.SignInAgain = "/log-in")`),
  a browser whose session ended goes there rather than to the provider, `?returnUrl=` the page it was on under the web's
  path base: a page by a redirect, htmx by `HX-Redirect`, a live page by `levee:sign-in` and its recheck, and an htmx
  request the platform refuses as no one. The page, its GET and its POST, and the web's sign-in, guest start and same-site
  step it links to, answer a browser still sending the ended session's cookie as no one. `MapLeveeSignIn` stays mapped for
  the page's link to the provider, and refuses to start with a page that isn't a literal path of the web's own or is one
  of Levee's paths. Unset, nothing changes ([Webs](docs/web.md#in-production),
  [the decision](docs/decisions/the-apps-own-page-signs-in-again.md)).
- **An htmx request whose session ended goes back to its page behind a proxy that names the default port** (`Host:
  web.test:443`), where it went back to the web's root; and a live page whose path reads as another host's (`//host/…`)
  signs in again with no `returnUrl`, rather than one the app's page would have to refuse.
