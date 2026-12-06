---
status: open
release: 0.8.0
from: a trial
---

# Refuse a route of the Host's own that sends a link's token for the operation to check

Slotted into 0.9.0, among the gaps a trial found: a sign-in operation marked on its contract, so a Host route sending any
other operation with a `[Secret]` in its input as a principal it makes there is refused. Until then the docs carry it: a
route whose credential is in its URL (a note's share link, a receipt opened from an email) is a Projection's, or a Host's
own route, and either way its caller is the principal the app's authentication makes from the token: a principal scoped
to what the link opens, which the access policy grants that one thing. Never a `SystemPrincipal` or an
`AnonymousPrincipal` sending an operation with the token in its input for the handler to check.

**Why:** In the alpha.5 trial one agent mapped a link's page in its Host, sent the read as an inline `SystemPrincipal`
with the link's token in the input, and had the handler compare it: the operation authenticated, which the
access policy never sees, and the system read a tenant's record for anyone holding a string. LEVEE021 refuses that shape
in a Projection, where no principal is made, but a Host makes principals, and sign-in stays there
([sign-in endpoints](sign-in-endpoints-stay-in-the-host.md)): a sign-in route is the same shape in the code (a Host route,
a principal made inline, a credential in the input, the handler checking it), and the one place it's right, since
establishing who the caller is is what it does. Nothing the compiler sees tells the two apart: not the principal's type,
not `Internal`, not a `[Secret]` in the input, not the scope (a tenant's sign-in names its tenant), not whether it reads
or writes. A rule needs a fact in the code that says which operation establishes a caller, such as a sign-in marked on its
contract, so that a Host route sending any other operation with a `[Secret]` in its input as a principal it makes there
is refused.
