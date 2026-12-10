---
bump: minor
---

## Levee.Identity
- **`SignInAttempt.Memberships` and `SignInAttempt.Invitations`:** the person's partitions and organizations, and the
  invitations pending to their verified addresses, read as they are each time the decision is asked, so an app that admits
  a web only to members admits an invitee before their first membership.

## Docs
- **[Sign-in](docs/sign-in.md#staff-and-who-signs-into-which-web):** what the decision is asked with.
