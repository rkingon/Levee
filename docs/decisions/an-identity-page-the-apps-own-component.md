---
status: open
release: 0.15.0
from: an audit
---

# A sign-in page of Levee.Identity's, the app's own component

Open, for 0.17.0 ([the roadmap](../roadmap.md#0170)): each page Levee.Identity renders (Login, Code, Register, Passkeys,
Password, ExternalLogin, Logins, Logout, Consent, Consents, Device, and the pages a refusal or an error shows) becomes the
app's component, named where the Host composes sign-in (`o.Pages.Login<MyLogin>()`, as a web names its own), rendered in
the app's layout from the state Levee gives it and posting back to the handlers Levee keeps.

Until then the pages are the provider Host's defaults, Razor Pages of Levee.Identity's in the `Identity` area, in its
plain layout. The Host restyles every one at once by its own layout at the layout's path, and replaces any one by a page
of its own at the same path (`Areas/Identity/Pages/Account/Login.cshtml`), as a Razor class library's page is replaced:
that page and its handlers are the Host's, held to the same declarations ([Sign-in](../sign-in.md)). Levee.Web's pages
are the web's components already ([an app's routes are its own](an-apps-routes-are-its-own.md)).

**Why:** an app owns every page its people see. A web's sign-in reached it in 0.15.0; the provider's pages carry the
guest, consent and code flows just made to hold, so they move in a release of their own rather than beside that work.
