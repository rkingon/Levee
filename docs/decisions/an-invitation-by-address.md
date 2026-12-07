---
status: built
release: 0.8.0
from: a trial
---

# Inviting someone to a tenant by their email address, before they have an account

Built: `IInvitations.InviteAsync(address, role, expiresAt)` in the tenant's write keeps a pending invitation to an email or
phone number (`[Personal]`), refreshed if invited again, never granting more than its inviter holds (`access.beyond_issuer`).
The invitee accepts with their own write in the tenant, `Joins = Join.Invited`: as it opens, the pending invitation to one
of their verified addresses becomes their membership, or it's `scope.uninvited`. What's verified is the provider's
(`IVerifiedAddresses`: Levee.Identity's confirmed email and phone, and since then [an email a provider the app trusts
vouches for](a-providers-vouched-email-matches-an-invitation.md); an app on another provider registers its own), so an
emailed code's first sign-in, or a guest verifying, lands a new person in the tenant. They list and decline their own
(`MineAsync`, `DeclineAsync`); the tenant lists and revokes its own, each pending, accepted, declined, revoked or expired.
Its email is the app's internal operation, declared with `Invitations(...)` and enqueued by Levee as a job with the
invitation, as its inviter.

**Why:** an owner only knew how to grant by subject, an opaque id they can't know, and reading Identity's users from an
operation is refused (LEVEE043), so every product would write its own invitations table and its own matching. Matching a
verified address instead of a token in the link means no secret is mailed or kept, a forwarded email lets no one else in,
and Levee never looks up who holds an address, so inviting one no one holds answers the same. Accepting explicitly, as a
write, is the invitee's consent, and the same join as founding.
