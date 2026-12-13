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
return addresses the same way, Development's sign-in (`/_levee/sign-in`) included, for its form and its redirect.

**Why:** a return address is the caller's input; one that isn't local is refused quietly, never a 500. A browser drops a
tab or a newline from a URL, so `/`, a tab, `/` is another host; and `~/` is the app's root to ASP.NET alone, never to the
browser a link is written for.
