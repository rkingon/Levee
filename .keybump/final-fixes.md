---
bump: minor
---

## Upgrading
- **An endpoint of the app's own mapped at the very path one of Levee's answers refuses the start:** its route a literal
  path (no parameter, no constraint), the same as Levee's ignoring case, as routing compares literals, on a method both
  take or on every method (a `GET /sign-in` or a `Map("/sign-in", ...)` beside `MapLeveeSignIn()`, a `POST /ops/<an
  operation's name>`, a probe's path, a provider page's); or at a path Levee answers on every method whatever the app maps
  (OpenIddict's `/connect/*`, the discovery documents, an OpenID Connect callback), or beneath a prefix it answers whole (a
  web's built assets, `/dist`; a tenant's schemes' callbacks), where it started and failed on its first request (or never
  ran). The message names the setting that moves Levee's (`o.Paths.SignIn`, `o.Paths.Live`, `o.Paths.Assets`, ...), or
  says to move the app's where the path is a specification's. A Levee call is held to the endpoints of the builder it maps
  on: one mapped in a group, to that group's, each at its path beneath the group's prefix. Nothing else is checked: a route
  of the app's with a parameter, a constraint, a catch-all or a complex segment, anything in a group whose prefix has one
  or that holds its endpoints to a host, an endpoint held to a host (the app's or Levee's), one on another method, or one
  in another branch's `UseEndpoints` is left to routing and starts.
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
- **`MapLeveeOperations` and `MapLeveeHealth` refuse an endpoint of the app's mapped at their very path**, beneath a
  group's prefix where they're mapped in one (a probe's, the catalog's, an operation's by its name), on a method both take.

- **Two of the Host's paths that meet are refused with the Fix on the one the app moved** (`o.Paths.Ready = "/health/live"`
  names `o.Paths.Ready`), where it named whichever it met first.

## Levee.Identity
- **Two of the provider's paths that meet, or one beside the Host's, are refused with the Fix on the one the app moved**
  (`o.Paths.Token = "/connect/authorize"` names `o.Paths.Token`, `o.Paths.Keys = "/health/live"` names `o.Paths.Keys` on
  `AddLeveeIdentity`).
- **The provider's endpoints, pages and documents are held apart from the app's endpoints mapped at the same literal path
  as the Host starts:** OpenIddict's, the specifications' documents (a protected resource's by its path), a tenant's
  schemes' callbacks (every path beneath them), and each sign-in page (an app's own page at a page's area path is that page,
  never a clash).

## Levee.Web
- **`LeveeWebPaths.Assets` and `LeveeWebPaths.DevelopmentAssets`:** where the build and Vite are served, each the app's to
  move, validated as the web's other paths, only the one this environment serves claimed.
- **A return address leaves the web's mount by no spelling:** the mount is compared as the proxy forwarded it, by case
  (`/App/orders` under `/app` is the web's root), and the address goes on written from what it decodes to (`/%61pp/orders`
  is `/app/orders`), for a `returnUrl`, a form's `Referer`, htmx's `HX-Current-URL` and a sign-in's "Try again".
- **The web's sign-in refuses an endpoint of the app's mapped at its paths or OpenID Connect's callbacks, and the web one
  beneath its assets' prefix**, as it starts, its route a literal path.

## Levee.Client
- **A `LeveeClientOptions.Prefix` written without its leading `/` (`"ops"`, as 0.14 took it) is read beneath the base
  address**, as `"/ops"` is; one that leaves it (`../ops`, another origin) is still refused.

## Docs
- **The principles and AGENTS.md say whose pages are whose in 0.15:** a web's are its own components; Levee.Identity's are
  the provider Host's defaults, each replaced by a page of the Host's at its path, until 0.17.0 makes them the app's
  components ([decision](docs/decisions/an-identity-page-the-apps-own-component.md), [roadmap](docs/roadmap.md)).
- **The release's notes name the 0.15 paths** (`/sign-in`, `/sign-out`, `/sign-in/continue`, `/guest`), and say that
  0.14's `/_levee/guest?resume=1` is mapped by nothing.
