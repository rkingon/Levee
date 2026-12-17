---
bump: patch
---

## Levee.AspNetCore
- **A Host whose key ring isn't its replicas' says so:** the first time a Host is sent a resumable stream's position
  sealed under a key its Data Protection ring doesn't hold, as a replica keeping a ring of its own seals it, it logs a
  warning with its `Fix:` (one key ring every replica shares), once; the stream is read whole, as a reset, as before. A
  position altered or expired under a key of the Host's own ring, the one it seals with or one its key manager keeps from
  before a rotation, logs nothing; rings that give every key one id (an ephemeral provider's) can't be told apart and are
  never warned of.

## Levee
- **The 0.18 upgrade says what holds:** only a destructive change of staff's administration is approved call by call
  (founding an organization and inviting a member run as sent; a key or a client asked for is a receipt whose secret staff
  take on the Host's page); a delivery's handler sends another operation as the platform through an interface a
  Composition class implements, never by making the principal itself (LEVEE021); and a policy under Levee's name that's
  exactly an installer's is moved by the read-once migration like Levee's own.
