---
status: built
release: 0.0.1-alpha.6.6
from: a consumer
---

# A webhook's caller verified from its raw body, which the route still reads

Built: `Request.LeveeRawBodyAsync(maxBytes, ct)` reads the body once, holding it to the cap as it's read (by its
`Content-Length`, or as a chunked body arrives), and keeps the bytes for the request. The caller delegate verifies the
vendor's signature over them and makes a principal for that connection; the route's `LeveeBody<T>` binds the same bytes.
A body over the cap is 413: answered as a problem in `MapLeveeApi`'s group before anything is sent, and by the route
itself when it's hand-written. The webhook's shape is documented: the connection's secret looked up where the app
composes, the access policy granting the connection what it sends.

**Why:** every app that takes a vendor's callbacks verifies a signature over the bytes as sent, and the caller is the
place a request's identity is decided (LEVEE021). The delegate couldn't read the body without leaving the route's
`LeveeBody<T>` an empty stream, which pushes the check into the operation, a `SystemPrincipal` sending what the payload
says, past the access policy. A delegate reading the body also had no bound, and a body over one the server held was
answered as the identity store failing (`caller.unconfirmed`, retry), not as too large.
