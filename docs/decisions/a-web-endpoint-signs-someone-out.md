---
status: built
release: 0.13.0
from: a consumer
---

# A web's endpoint that signs someone out and sends them on

Built: `LeveeSignIn.SignOut(returnUrl)`, an endpoint's result beside `SignInAsGuest`: the acts of `POST /_levee/sign-out` (the
refresh token revoked at the provider, the web's cookie cleared, the provider's session ended so the next sign-in doesn't
come straight back as the same person), then back to `returnUrl`, a path of the web's own, else 400. A guest the web made on
its server, or no one, goes straight back; htmx is answered with `HX-Redirect`; under Development's sign-in its cookie is
cleared. `POST /_levee/sign-out` keeps its own answer to a return elsewhere, signing out to the web's root.

**Why:** an app's rule about who is signed in ("a verified person with no household isn't") is checked where the sign-in
lands, and had no server-side way to undo it. The result checks no antiforgery token itself (the web checks the page's on
the app's endpoint, as on any post), and a GET a link reaches would sign out whoever follows it, so its place is the
app's own decision after its own check. That rule belongs there rather than in the sign-in decision of a web whose
guests sign in, which must admit a first-time person for the guest's work to reach them.
