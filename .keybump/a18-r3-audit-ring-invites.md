---
bump: patch
---

## Levee
- **The audit shows a client's id as long as it always has:** an app's own delegate names its client without the identity
  provider's bound, so `levee.audit.query` reads back a readable id of up to 200 characters, as before 0.18; the provider
  still takes one of at most 100.

## Levee.AspNetCore
- **`ResumeSealedElsewhere` is said only of a key the Host's ring doesn't hold:** a position expired or altered under a key
  the ring rotated from and still keeps (its key manager's) is a reset with no warning, as one under the key it seals with
  is.

## Docs
- Admin, sign-in and the 0.18 upgrade say what inviting to an organization needs: every word of the role it invites (a
  member's to invite a member, the top role's to invite an owner); founding needs every word of the top role.
