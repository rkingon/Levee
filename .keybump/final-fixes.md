---
bump: minor
---

## Upgrading
- **An endpoint of the app's own that answers what Levee answers refuses the start:** one routing would choose over
  Levee's, or tie with, for a request Levee's is there for (a `GET /sign-in` beside `MapLeveeSignIn()`, a `POST
  /ops/<an operation's name>`, a probe's path, a provider page's), or one at a path Levee answers before routing
  (OpenIddict's `/connect/*`, an OpenID Connect callback, beneath a web's built assets, `/dist`), where it started and failed
  on its first request (or never ran). The message names the setting that moves Levee's (`o.Paths.SignIn`, `o.Paths.Live`,
  `o.Paths.Assets`, ...), or says to move the app's where the path is a specification's. One routing tells apart (another
  method, a constraint the request fails, a fallback, a narrower host, another branch's `UseEndpoints`) starts. A Levee
  call is held to the endpoints of the builder it maps on: one mapped in a group, to that group's.
- **A Levee call that maps in a host composing none of what it maps is refused as it maps:** `MapLeveeHealth()` or
  `MapLeveeOperations()` with no `AddLeveeOperations`, `MapLeveeSignIn()` with no `AddLeveeSignIn`, the message naming the
  registration, so every path Levee maps is held apart from the app's endpoints as the Host starts.
- **`LeveeDeviceSignIn` takes no handler:** its third argument is the proxy a device reaches the provider through
  (`IWebProxy`), its transport its own, since a handler of the caller's that follows redirects can't be told from one that
  doesn't. A device that passed one for a proxy passes the proxy.
- **A web's built assets are served at `o.Paths.Assets`** (`/dist` unless moved), and Vite at `o.Paths.DevelopmentAssets`
  (`/_vite`) in Development: an app that serves `/dist` itself moves Levee's, `AddLeveeWeb(o => o.Paths.Assets = "/static/web")`.
  The build is still written to `wwwroot/dist`.

## Levee
- **What a Host composes is checked again once it has started:** each call that maps adds its check, whatever builder it's
  given (a group's, conventional `UseEndpoints`), run by the unit of work's package, a web's or sign-in's before the Host is
  taken as started, so the start fails even where a pipeline's error would be a page (`CaptureStartupErrors`).

## Levee.AspNetCore
- **`MapLeveeOperations` and `MapLeveeHealth` refuse an endpoint of the app's that would take their requests**, at their
  final route, a group's prefix included; one routing tells apart (another method, a constrained parameter, a fallback) starts.

- **Two of the Host's paths that meet are refused with the Fix on the one the app moved** (`o.Paths.Ready = "/health/live"`
  names `o.Paths.Ready`), where it named whichever it met first.

## Levee.Identity
- **Two of the provider's paths that meet, or one beside the Host's, are refused with the Fix on the one the app moved**
  (`o.Paths.Token = "/connect/authorize"` names `o.Paths.Token`, `o.Paths.Keys = "/health/live"` names `o.Paths.Keys` on
  `AddLeveeIdentity`).
- **The provider's endpoints, pages and documents are held apart from the app's endpoints as the Host starts:** OpenIddict's,
  the specifications' documents, a tenant's schemes' callbacks, and each sign-in page (an app's own page at a page's area
  path is that page, never a clash).

## Levee.Web
- **`LeveeWebPaths.Assets` and `LeveeWebPaths.DevelopmentAssets`:** where the build and Vite are served, each the app's to
  move, validated as the web's other paths, only the one this environment serves claimed.
- **A return address leaves the web's mount by no spelling:** the mount is compared as the proxy forwarded it, by case
  (`/App/orders` under `/app` is the web's root), and the address goes on written from what it decodes to (`/%61pp/orders`
  is `/app/orders`), for a `returnUrl`, a form's `Referer`, htmx's `HX-Current-URL` and a sign-in's "Try again".
- **The web's sign-in refuses an endpoint of the app's at its paths or OpenID Connect's callbacks, and the web one beneath
  its assets' prefix**, as it starts.

## Levee.Client
- **A `LeveeClientOptions.Prefix` written without its leading `/` (`"ops"`, as 0.14 took it) is read beneath the base
  address**, as `"/ops"` is; one that leaves it (`../ops`, another origin) is still refused.

## Docs
- **The principles and AGENTS.md say whose pages are whose in 0.15:** a web's are its own components; Levee.Identity's are
  the provider Host's defaults, each replaced by a page of the Host's at its path, until 0.17.0 makes them the app's
  components ([decision](docs/decisions/an-identity-page-the-apps-own-component.md), [roadmap](docs/roadmap.md)).
- **The release's notes name the 0.15 paths** (`/sign-in`, `/sign-out`, `/sign-in/continue`, `/guest`), and say that
  0.14's `/_levee/guest?resume=1` is mapped by nothing.
