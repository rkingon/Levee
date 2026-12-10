---
status: built
release: 0.12.0
from: a consumer
---

# Staff granted by the platform, matched at first sign-in

Built: `o.Staff()` declares that Levee keeps the platform's staff; `IStaff`, in the platform's write, grants an address or
an email domain (`GrantAsync`, `GrantDomainAsync`), revokes and lists; a grant (`StaffGrant`) is to one target,
`StaffTarget.Address` or `StaffTarget.Domain`, never both. A grant matches a person as they sign in through
Levee.Identity by a verified address, a provider-vouched email's included (an address's grant the first person, a
domain's each one), every grant the sign-in matches recorded at once, and from then by their subject; the decision is told (`attempt.Staff`) and still says which web admits staff. A session admitted as staff under
a grant is held to it as each token is used, and a refresh keeps it whatever grant matches since: revoked, it's refused
from the next call, a code or refresh token issued under it included, once every Host that validates or introspects the
token runs 0.12.0. The Host starts only where the database keeps staff.

**Why:** `Decides` is a read, so an app could neither link a staff member to the subject they sign in as nor revoke one
anywhere but its own table, read only at the next refresh. A grant the platform's write makes, matched by the addresses
Levee already proves for invitations, is the shape every app wrote around its decision.
