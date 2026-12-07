---
status: built
release: 0.9.0
from: the maintainer
---

# An invitation's email that's never sent because its inviter left, or the app can't restore them

Built: the delivery is enqueued with the invitation, in its transaction, as the platform
(`InvitationSender.Subject`, `levee.invitations`), and runs as it. The inviter is named in its input
(`InvitationDelivery.InvitedBy`). The access policy grants the delivery to that sender alone, both as it's enqueued and as it
runs: `("<your-access>", { Subject: InvitationSender.Subject, Kind: SubjectKind.System }) => null`. A sender the policy
doesn't grant refuses the invitation, so none is kept unannounced.

**Why:** enqueued as the inviter, the email depended on the app restoring them (`IJobPrincipals`) and the policy still granting
them the send, so an inviter removed or unrestorable stranded it. The invitation was the inviter's to make; sending it is
the platform's.
