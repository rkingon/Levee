---
status: built
release: 0.20.0
from: a consumer
---

# A session that ended signs in again on the app's own page

Amended by [A web signs in only on its own page](a-web-signs-in-only-on-its-own-page.md): since 0.20.1 the paths beneath
the page answer the ended cookie as no one too, and `o.Paths.SignIn = null` maps no provider sign-in.

Built: `LeveeWebPaths.SignInAgain` names the app's own sign-in page (null unless named), and every way Levee sends a
browser whose session ended to sign in goes there rather than to the provider, `?returnUrl=` the page it was on (its path
base and query with it): a page by a redirect, htmx by `HX-Redirect`, a live page's stream by `levee:sign-in` and its recheck
by its header; an htmx request the platform refuses as no one goes there too, so a browser past the ended moment lands where
one inside it does. For the thirty seconds a session's cookie is read as ended, the page answers it as no one, its GET and
its POST (its steps post to the page itself), and so do the web's sign-in, guest start and same-site step it links to, as a
navigation reaches them; anything else sent with it is still answered as ended. A fragment or live region of the page itself
refused as no one leaves the browser on the page, so it never loses where it goes back to by being sent there again. A guest's sign-in still to be answered is
recovered through the web's sign-in, as before, and carried by the next sign-in from the page, first-party or through it.
`MapLeveeSignIn` maps what it always did; the page links to its `GET` for the provider's own pages (a passkey, an external
login), and sends a person it signed in on through it, which goes straight back to the address held to the web's own.
`MapLeveeSignIn` refuses to start with a page that isn't a literal path of the web's own, or that is one of Levee's paths or
the provider's callbacks ([Webs](../web.md#in-production)).

**Why:** a web signing people in from its own pages (first-party sign-in, 0.19.0) had them sent to the provider's code page
whenever their session ended, before any code of the app's ran, so it couldn't send them anywhere else; naming its own page
as `o.Paths.SignIn` was refused as Levee's sign-in's path, and dropping `MapLeveeSignIn` dropped sign-out, guests and the
same-site step with it. One optional path, read where Levee already decides where a browser signs in, is the smallest seam:
the page, its flow and how it looks stay the app's.

**Not taken:**
- Levee not mapping its sign-in where the app names its page: a second public way to challenge the provider for the page to
  call, and a route whose owner depends on an option.
- A start refusal where no endpoint of the app's answers the page: it may be a Razor component, MVC, a fallback, a route with
  a parameter or another branch's, which Levee's route checks leave to routing; one it couldn't judge would refuse an app
  that works.
- Everything beneath the page answered as no one: a stale form's post to a path beneath it would run as no one, which the
  ended moment exists to prevent.
- A page that requires sign-in (`[Authorize]`) sent there too: its challenge is ASP.NET's default challenge, the provider's,
  which an app names its own as ASP.NET lets it.
