---
status: held
release: 0.0.1-alpha.1
from: app-a
---

# Declare a shared refusal (`because.*`) once, not on every operation

Declare it on each operation that can return it; share the code as a constant.

**Why:** An operation's error codes are its contract, read by every client from the catalog. One the operation can
return but doesn't list is one no client expects.
