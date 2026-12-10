---
status: built
release: 0.12.0
from: an audit
---

# An authorization code exchanged exactly as registered

Built: a code's exchange names the redirect URI exactly as the app wrote it in `AuthorizationCodeClient`, never .NET's
canonical form of it, and a token request goes to the token endpoint's path and query exactly as written, a
client-credentials token's too: no dot segment resolved, no escape undone, no empty segment collapsed, and a first
segment with a colon sent as a path, never read as a scheme. A token endpoint that can't be sent as written (a fragment,
which RFC 6749 gives a token endpoint none of, or a character a request carries only escaped) stops the Host at the start,
and one its settings move to after is refused before a code is spent. A request's trace and logs now show the path as Levee
wrote it, its dot segments and escapes included, where they showed .NET's canonical form. A client-credentials endpoint's client is a named one the app may add a handler to, and one that rewrites
the path is the app's own, as before; an authorization code's endpoint has no handler but Levee's.

**Why:** 0.11.0's release audit found both normalized. A vendor that compares the redirect URI byte for byte refuses an
exchange that names `https://app.example/cb` where the authorization request named `https://App.example:443/cb`, and a
code is spent once; one that routes on the path as written never sees the request, or, for a colon in its first
segment, Levee refused it only after the code was recorded spent.

**Costs:** a token endpoint written with a raw space or a letter outside ASCII, which .NET escaped as it sent, is refused
at the start: it's written percent-encoded, as the vendor documents it.

Not taken:
- **Escaping what can't be sent as written:** escaping is itself a rewrite of the path, the thing this decision stops.
- **The redirect URI held to RFC 6749's shape (no fragment):** the vendor holds it to what was registered, and the
  authorization request, which the app builds, names it first; Levee sends it as that request did.
