---
status: built
release: 0.12.2
from: a consumer
---

# A vendor's form-encoded callback beside Levee.Identity, its bytes intact

Built: a Host on Levee.Identity reads a bearer token from the `Authorization` header alone, never from a form body or the
address, so a form-encoded callback verified by a signature over its bytes (a vendor's webhook) reaches its endpoint as
it was sent. A token in a form or the address authenticates no one; on a marked resource it's refused 401 as before
([Third-party clients](../sign-in.md#third-party-clients)).

**Why:** OpenIddict's validation, by default, read every form-encoded request's body for an `access_token` as the Host
authenticated it, which consumed the body before the endpoint could verify it. A token in the address is in every log it
passes through, and Levee sends one nowhere but the header.
