---
status: built
release: 0.10.0
from: a consumer
---

# A separate person kind for operators (Staff vs Member), signed in through Levee.Identity

Built: `Caller.Staff`, a token's `levee_caller` of `staff`, mapped to the app's `[SignedIn(Caller.Staff)]` record. Staff sign
in as people do; the app's sign-in decision says who's staff, per client. A staff record is no `IMemberPrincipal` and
holds no membership (its `MineAsync` is refused), the access policy grants it what it reaches, and its `Kind` is
`SubjectKind.Operator`, so what staff do is recorded as an operator's and left out of a drain of what customers did; LEVEE044
refuses a staff record that's a member, a scoped or access-limited credential, or not an operator.

**Why:** an app's staff and its customers sign in through the same provider but aren't the same caller: one belongs to
tenants by membership, the other reaches the platform by the policy and is kept apart in the audit and the drains. With
one person kind, every app told them apart with a claim of its own or an admission, and a token's caller was a person
whose memberships said nothing of what staff may do.
