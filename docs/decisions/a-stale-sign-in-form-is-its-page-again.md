---
status: built
release: 0.15.0
from: a trial
---

# A sign-in form another tab outdated is its page again, never a blank 400

Built: a form on Levee.Identity's pages whose antiforgery token no longer holds (another tab signed in or out since it
rendered, the browser's antiforgery cookie gone) is answered 303 to the page it was on, shown again with a fresh token
and "This page expired. Please try again." (`?expired=1`, which the layout shows): the sign-in page with its return, the
registration page with its own, a code's page with its flow, wherever the Host moved them under its path base. The post is
never replayed: the person sends it again, as whoever the browser is now. A form posting to another page than its own
(registration's code form) names the page it's on, held to the sign-in and registration pages beneath the Host's mount. A
passkey's options asked by the page's script with such a token are answered 400 "This page expired. Reload it and try
again.", which the script shows.

**Why:** a token is bound to who the browser was when the page rendered, so a second tab's sign-in outdates every form
the first tab still shows; the framework's answer, an empty 400, left the person nowhere. Showing the page again keeps
the antiforgery check whole (nothing posted with the old token goes through) and costs one more click.
