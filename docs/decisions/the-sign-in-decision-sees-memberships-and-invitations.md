---
status: built
release: next
from: a consumer
---

# The sign-in decision sees the subject's memberships and invitations

Built: `SignInAttempt.Memberships` (partitions and organizations, each with its role and level) and
`SignInAttempt.Invitations` (pending to the person's verified addresses, partitions' and organizations'), read by Levee as
the person, in their own unscoped read, each time the decision is asked; a guest's are empty. An app that admits a web
only to members admits an invitee before their first membership, to accept it. A failure to read them is
`temporarily_unavailable`, refusing nothing for good, as a decision that can't answer is.

**Why:** the decision is sent as the system, and both `MineAsync` reads answer only a member asking for themself (an
invitation's by their verified addresses), so an app that admits only members had no way to read who's one. Read before
the decision and handed to it, they're the person's own as the dispatcher holds them; the app carries what it needs into
its operation, which the audit keeps.
