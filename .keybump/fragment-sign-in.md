---
bump: minor
---

## Levee.Web
- **A fragment is held by the web's sign-in as a page is.** A session that ends on a fragment's request (its refresh
  refused, its lifetime over, its cookie no longer holding, or no access token in it) sends the browser to sign in again
  and back to the page it was on, as the page's own request does: htmx is answered 401 with `HX-Redirect` to
  `/_levee/sign-in?returnUrl=<the page>` (`LeveeSignIn.SignInPath`, mapped by `MapLeveeSignIn`), where it was told to
  reload with the cookie already cleared and so showed the page as no one. A live page's stream opened on an ended
  session is answered `levee:sign-in`, and its recheck 401 with where to sign in, on whichever replica it lands; the
  runtime goes there and back. A refresh answered with no access token ends the session rather than send it on as no one
  ([decision](docs/decisions/a-fragment-held-by-the-webs-sign-in.md)).
- **A live page's push carries a token that holds.** Under `AddLeveeSignIn`, a stream pushes nothing once its session's
  token is due a refresh it can't make: it ends there, the browser opens it again, its request refreshes the session, and
  the page is brought up to date. It used to push with the token it opened with until the platform refused it and closed
  the stream for good.

## Docs
- [Webs](docs/web.md#signing-in) says what each request is answered when its session ends, and
  [Live pages](docs/web.md#live-pages) that a push carries a token that holds.
