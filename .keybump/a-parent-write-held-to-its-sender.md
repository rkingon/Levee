---
bump: patch
---

## Levee
- **A write at a parent's level sends nothing from its handler, and is never sent from inside another operation,** as
  its run-time checks have said since alpha.6.5: both read the running handler after the call's own observation had
  already set it aside, so neither fired. They now read the sender the call was observed with, and refuse as the bug
  they describe, before the sent call opens a transaction that could wait on its sender's membership rows.
