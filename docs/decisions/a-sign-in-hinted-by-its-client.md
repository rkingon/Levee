---
status: open
release: next
from: a consumer
---

# A sign-in hinted by the client that asks for it (`login_hint`)

Open, slotted into [0.13.0](../roadmap.md#0130): the authorization request's `login_hint`, read as an address of a
declared code method, prefills the sign-in page; it never sends a code, signs anyone in, or says whether the address has
an account.

**Why:** a client that already knows who's arriving (a link sent to a lead, an app's own account screen) has the person
type an address it holds, and OpenID Connect names the parameter for it.
