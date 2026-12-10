---
bump: patch
---

## Levee.Identity
- **`SignInAttempt.Memberships` and `SignInAttempt.Invitations` are read as of one moment:** read one after the other, an
  invitation accepted between them was in neither, so a decision admitting members or invitees refused the person, and a
  refresh it refused revoked their authorization. An acceptance committing as they're read now shows its invitation or the
  membership it became.
