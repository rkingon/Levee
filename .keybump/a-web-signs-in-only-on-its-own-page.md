---
bump: patch
---

## Upgrading
- **`LeveeWebPaths.SignIn` is `string?`:** null is a web that signs in only on its own page. Code that reads
  `o.Paths.SignIn` and passes it where a `string` is expected sees a nullable warning (an error under warnings as errors):
  read it as `o.Paths.SignIn ?? o.Paths.SignInAgain ?? throw new InvalidOperationException("No sign-in path.")`
  (`MapLeveeSignIn` refuses to start with neither), or keep the path the app set. A web that leaves it set keeps the
  provider's sign-in mapped; no schema changes, and a 0.20.0 Host runs on the database a 0.20.1 Tool upgraded.
- **The paths beneath the app's own sign-in page answer a session that just ended as no one:** a web naming
  `o.Paths.SignInAgain` whose own endpoints beneath that page relied on the ended moment answering as ended (an endpoint
  that isn't a sign-in step) moves them elsewhere.

## Levee.Web
- **The app's own sign-in page lays its steps out beneath it:** for the thirty seconds a session's cookie is read as
  ended, the page named `o.Paths.SignInAgain` and every path beneath it, any method, answer it as no one (`/log-in/verify`;
  `/log-in-x` is another page, still answered as ended; a path of Levee's own beneath it keeps its own answer), and a
  fragment or live region of a step refused as no one leaves the browser where it is ([Webs](docs/web.md#in-production)).
- **A web signs in only on its own page:** `o.Paths.SignIn = null` beside `o.Paths.SignInAgain` maps no provider
  sign-in, and everywhere Levee would send a browser to it goes to the page instead; a guest's work a sign-in is still to
  move is moved by the page's first-party sign-in, also while the guest's session waits on that move. Sign-out, the guest
  start and the same-site step stay mapped. `MapLeveeSignIn` refuses to start with neither named
  ([the decision](docs/decisions/a-web-signs-in-only-on-its-own-page.md)).
