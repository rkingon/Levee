---
status: built
release: 0.9.0
from: a trial
---

# Refuse a route of the Host's own that sends a link's token for the operation to check

Built: a sign-in says so on its contract, `[Operation(..., SignsIn = true)]`, and in a Host a send of any other operation
whose input carries a `[Secret]`, as a principal made where it's sent (a `new` or `with` of one, inline, a local of the same
body, or a static or read-only field or property of the Host's initialized with one), fails the build (LEVEE045). A link's
route makes its caller from the token where the app authenticates: a principal scoped to what the link opens, which the
access policy grants that one thing, sent as.

**Why:** In the alpha.5 trial one agent mapped a link's page in its Host, sent the read as an inline `SystemPrincipal`
with the link's token in the input, and had the handler compare it: the operation authenticated, which the
access policy never sees, and the system read a tenant's record for anyone holding a string. LEVEE021 refuses that shape
in a Projection, where no principal is made, but a Host makes principals, and sign-in stays there
([sign-in endpoints](sign-in-endpoints-stay-in-the-host.md)): a sign-in route is the same shape in the code (a Host route,
a principal made inline, a credential in the input, the handler checking it), and the one place it's right, since
establishing who the caller is is what it does. Nothing the compiler sees tells the two apart: not the principal's type,
not `Internal`, not a `[Secret]` in the input, not the scope (a tenant's sign-in names its tenant), not whether it reads
or writes. The sign-in marked on its contract is the fact that does, so every other operation sent that way is refused.
