---
status: built
release: 0.0.1-alpha.1
from: a consumer
---

# Code run as the database's owner before the app exists (migrations, role bootstrap)

The `Tool` role: an executable nothing references, owning its transaction.

**Why:** It must own its transaction, so it can't be an adapter the dispatcher drives. Narrow on purpose: every other
rule holds, so it doesn't become where rule-breaking code goes. With it, adapters implement ports only.
