---
status: built
release: next
from: an audit
---

# A return address judged local as the browser reads it

Built: sign-in's check of a return address (`Addresses.Local`) keeps one only where ASP.NET's `IsLocalUrl` would, and
only root-relative: `/`, not then `/` or `\`, no control character anywhere, and never `~/`. Any other is home, `/`, so a
page that goes on to it (the external login's confirmation, its decline, a code's sign-in) redirects and never answers
500, a return address a cookie kept from an earlier release included. A web's own sign-in (`LeveeSignIn.Local`) holds its
return addresses the same way, and sends a bad one home too, never a 400: its sign-in path (`/_levee/sign-in`, or the
app's own), a guest's start (`/_levee/guest`, `SignInAsGuest`) and its link (`/_levee/guest/link`), an endpoint's
`SignOut`, and Development's sign-in, for its form and its redirect.

**Why:** a return address is the caller's input; one that isn't local is refused quietly, never a 500, and the same
everywhere a person is sent back: a 400 on the web's paths, where the provider's pages went home, stranded a link that
carried a bad one with no way on. A browser drops a
tab or a newline from a URL, so `/`, a tab, `/` is another host; and `~/` is the app's root to ASP.NET alone, never to the
browser a link is written for.
