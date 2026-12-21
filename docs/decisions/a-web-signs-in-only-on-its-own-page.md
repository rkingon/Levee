---
status: built
release: 0.20.1
from: a consumer
---

# A web signs in only on its own page, its steps laid out beneath it

Built: two seams on the app's own sign-in page (`LeveeWebPaths.SignInAgain`, [0.20.0](the-apps-own-page-signs-in-again.md)).
For the thirty seconds a session's cookie is read as ended, the page and every path beneath it answer it as no one, any
method, so a multi-step page lays its steps out as the app's are (`/log-in/verify`); a path that only begins with its name
(`/log-in-x`) is another, still answered as ended, as is one of Levee's own paths beneath it. A fragment or live region of a
step refused as no one leaves the browser there, as on the page: the head of the page and of each step names it
(`<ViteAssets>`, only there), so the runtime tells a step of the app's page from a page beneath the provider's sign-in, or
one of Levee's beneath the app's page, which goes to sign in as ever.
And `o.Paths.SignIn = null` is a web that signs in only on its own page: `MapLeveeSignIn` maps no provider sign-in, and
everywhere Levee would send a browser to it (a sign-in that didn't finish, a same-site step past its minute, a guest start
while a sign-in carrying the guest is still to be answered, an htmx request refused as no one) goes to the page instead.
`MapLeveeSignIn` refuses to start with neither named. Sign-out, the guest start and the same-site step stay mapped: a guest
is the provider's to make with no page, and an app's own challenge, `[Authorize]`'s included, is still the provider's, which
the same-site step serves ([Webs](../web.md#in-production)).

A guest's work a sign-in is still to move is moved on the page: its first-party sign-in carries the guest as the provider's
does, the live guest's or, with no one signed in, the one its ended session kept. While that move is under way the guest's
session can't be refreshed (the provider answers it as unavailable until the move settles), so where the web has no
provider sign-in, the page's steps run whenever the session is past its access token with a refresh unanswered and the
browser holds a move still to be answered, and nothing else does; with one, it's still the provider's sign-in that
finishes it, as before. A move the provider never recorded, for a guest whose session ended (no guest credential left to
prove it by), is answered as unavailable, the transfer kept, exactly as through the provider's sign-in: the page changes
where the sign-in happens, never what the merge can prove.

**Why:** a consumer's multi-step sign-in page had to post every step to its one path, the only one the ended moment
admitted; and a web signing people in first-party alone couldn't drop the provider's sign-in, since `MapLeveeSignIn` always
mapped it, and leaving `MapLeveeSignIn` out lost sign-out, guests and the same-site step with it. The page's subtree is the
app's by its choice of path; a stale form's post beneath it runs as no one, which on a sign-in page is what a step is. One
path made optional, read where Levee already decides where a browser signs in, is the smallest seam for the other.

**Not taken:**
- Refusing to start where the web starts guests and has no provider sign-in: whether the provider makes guests for the web's
  client is the provider's registration, unknowable as the web starts, and a guest made on the web's server
  (`SignInAsGuestAsync`) never passes the guest start; a refusal would turn away a web that works.
- A typed refusal at the guest start, or where a guest's move is to be finished: the move can be finished, on the page, and a
  refusal would strand the guest whose work it holds.
- A second option (`o.Paths.ProviderSignIn = false`) beside a nullable path: two ways to say one thing, and a combination to
  refuse. `o.Paths.SignIn` is `string?` now; code reading it sees that.
- A Levee helper for the page's way back once signed in: `LeveeSignIn.SignInAsGuest(returnUrl)` leaves anyone signed in who
  they are and sends them straight back to the address held to the web's own, as the provider's sign-in did. An app's own
  check (ASP.NET's `IsLocalUrl` and the path base) is one more place to hold a return address apart from a sibling app's.
- Holding the page's subtree apart from Levee's paths as the web starts: a 0.20.0 web whose provider sign-in sits beneath its
  page (`/log-in/provider`) would be refused; instead Levee's path beneath the page keeps its own answer.
