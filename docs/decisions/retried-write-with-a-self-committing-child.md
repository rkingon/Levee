---
status: open
release: 0.8.0
from: an audit
---

# A retried write whose operation sends another that commits on its own

Slotted into 0.9.0, among the gaps an audit found: an operation a retried write sent, which committed on its own, isn't run again
with the retry after the parent rolled back. How each intended child, and its input, stays the same across retries (two
calls to one child operation are two children) is the design's to settle.

**Why:** A key holds a write's own transaction, so a retry after it rolled back finds no key, and runs it again; an
operation it sent that committed on its own (a record kept whatever the first does) runs again with it. Such an
operation is retried by `LeveeClient` as any database write is.
