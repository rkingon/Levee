---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
---

# A vendor that refuses the platform's key answered as an unexpected response, a 409 to the tenant

Built: `reply.CredentialRefused(why)` in an action's read, `LeveeErrors.ProviderCredentialRefused`
(`provider.credential_refused`), of kind `Forbidden`, a 403, never transient. The call's span is tagged
`levee.provider.credential_refused`, and a billed send's record keeps it as its `Failure` beside the vendor's status.
Levee's own client credentials answer it too: a token endpoint refusing the app's client (`invalid_client`,
`unauthorized_client`), and a 401 to a token had afresh, which Levee answers without the action's read. LEVEE023's fix
for an `Error.Unavailable` in a read names it.

**Why:** `provider.unexpected_response` is a `Conflict`, which says the request met the resource's state, and it's the
code of a vendor breaking its contract: a revoked key read as one, misleading the tenant and the metrics alike. The
closed set already has the kind for "the platform's setup refuses this, and an operator fixes it": `Forbidden`, as
`effects.undeclared` and `scope.undeclared` are. A new kind would be one every projection, client and retry policy maps,
for a failure no caller acts on differently. `Unauthenticated` would have the caller sign in to the platform again;
`Unavailable`, or any 5xx, a client's generic retry policy send it again, a billed action billed again for each.
