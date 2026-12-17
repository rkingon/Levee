---
status: built
release: 0.17.2
from: a consumer
---

# A web's cookies named for its checkout in Development

Built: in Development every cookie Levee.Web names (antiforgery, the session's credentials, the Development sign-in's,
and its one-step cookies) carries its checkout after the web's name, eight characters of the hash of its content root
(`.Levee.Session.Acme.Web.k3J9xQ2a.<label>`). A name the app sets keeps it (but an antiforgery name under ASP.NET's own
`.AspNetCore.Antiforgery.` prefix, which Levee names as it did before), and outside Development every name is as it
was ([Antiforgery](../web.md#antiforgery)).

**Why:** a browser sends a host's cookies to every port, and two checkouts of one app run on localhost at once each hold a
key ring the other can't open. Named alike, one checkout's web read the other's session credential as one it couldn't
open and cleared it, signing the other checkout out, and its antiforgery and sign-in cookies overwrote the other's.

**What it costs:** a browser's cookies from before it are no checkout's in Development: it signs in again once there, and a
guest it held there starts afresh. Nothing deployed changes.

Not taken:
- **The port:** a name is fixed as the web composes, before any request names a port, and dev picks ports afresh.
- **The Identity Host's cookies:** they're ASP.NET Identity's, and the app's to name. Two checkouts' Hosts signed into in one
  browser sign each other's person out of the Host, never a web's session: a browser profile per checkout keeps them apart.
