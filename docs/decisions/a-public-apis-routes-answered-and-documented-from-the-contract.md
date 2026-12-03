---
status: built
release: 0.0.1-alpha.6.5
from: a consumer
---

# A public API's REST routes and their OpenAPI document

Built: `MapLeveeApi(prefix, caller, document)` groups a Projection's routes, each a minimal-API handler that returns the
operation it sends, answered by the dispatcher with the request's `Idempotency-Key`; `AddLeveeOpenApi(document)` is
ASP.NET Core's OpenAPI document of that group alone, each route shown as its operation: the wire's schemas, the
vocabulary's descriptions, its failures as problems with the codes it's known to answer (`x-levee-codes`), an optional
`Idempotency-Key` on a write, and its operation, access and effects as extensions. The routes stay the app's.

**Why:** every product that exposes an API to partners writes REST routes and wants a document generated, and ASP.NET
Core's, left alone, contradicts the wire: a value object as a record, an enum not by its names, a secret neither
write-only nor shown, no code a partner branches on, no idempotency, and the operation record the handler returns shown
as the answer. A route marked with the operation it sends would document a replay its handler might never forward, so
the route returns the operation and Levee sends it: what's documented is what runs. A write on GET, a route that
reshapes its body with ASP.NET's own binding, and an access word published as an OAuth scope (it's the policy's
vocabulary, not a token's) are each the wrong code this leaves no way to write.

Not yet: which code answers which status (a code's kind is chosen as it's returned, by the handler or an admission, so
the document would promise what nothing holds until each declares its kind and the dispatcher checks it), and the
document published beside `catalog.json` with `levee diff` failing on a change that breaks a partner.
