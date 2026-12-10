---
bump: patch
---

## Levee.Identity
- **An `IdempotencyKeyLifetime` of five minutes or less no longer strands a guest's promotion or a confirmed sign-out's
  operation before its first send:** the margin kept for a send in flight is at most half the lifetime, and a sign-out's
  first send, which nothing before it could have committed, is never held to it.
