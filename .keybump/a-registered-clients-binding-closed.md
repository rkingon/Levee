---
bump: patch
---

## Levee.Identity
- **A registered client is taken as bound to its scope key or its parent where its row is read,** one or the other, so
  its admission and its token each answer from that one binding; a row bound to both or neither is refused there. A
  client-credentials token's caller claim and the claim that binds it (`levee_scope`, `levee_parent`, or neither for the
  platform's client) are written from it together.
