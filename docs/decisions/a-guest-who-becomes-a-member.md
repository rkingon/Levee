---
status: built
release: 0.8.0
from: apps
---

# A visitor who builds something before signing in, and keeps it once they do

Built: `Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member))`. A web starts a guest with
no page, from a link to `/_levee/guest?returnUrl=` that `MapLeveeSignIn` maps (a challenge, so an endpoint of the app's
own returns `LeveeSignIn.SignInAsGuest(returnUrl)` as its result): a real principal from the provider (`levee_caller` =
`guest`), the app's `[SignedIn(Caller.Guest)]` record, an `IGuestPrincipal` held to a partition of its own, its subject,
with no membership row. The dispatcher refuses a guest any other partition and every scope, whatever the policy grants
(`scope.guest`), and so for its jobs and processes, which carry that they're a guest's. Verifying (a code, a passkey, a
password made for it) promotes it in place, its subject kept; signing into an account that exists merges it into that
one. Either way the app's internal, idempotent operation is sent once, in the guest's partition, as the system, before
the member's cookie is issued: its body is usually `IMemberships.GrantAsync(member, <top role>)`, so the partition
becomes the member's. The decision is recorded first (`identity.levee_guests`), so a stop between the operation and the
provider's own change is finished by the sweep; past the dispatcher's replay window it's left for an operator, never
sent again. A client address starts a few guests an hour; a guest unused for `GuestLifetime` is removed with its tokens;
what it made is the app's to keep or sweep.

**Why:** every sign-up funnel starts before sign-in, and every app invented a draft, a sandbox token and a merge, each
deciding who someone is in its own way. The guest's partition is its own, rather than a membership, because a membership is
changed only in a partition's write and a guest exists before any; granting the member that partition is the one write the
app already knows. A second table of Levee's (the guests) holds what Identity's schema has no place for: the decision that
makes a half-finished promotion resumable, and the per-address quota across replicas.
