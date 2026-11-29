---
status: open
release: 0.0.1-alpha.3
from: an audit
---

# A retried write whose operation sends another that commits on its own

Open. Waits for an app that sends one from a retried write; the child's own idempotency (or a key of its own) is what
would hold it.

**Why:** A key holds a write's own transaction, so a retry after it rolled back finds no key, and runs it again; an
operation it sent that committed on its own (a record kept whatever the first does) runs again with it. Such an
operation is retried by `LeveeClient` as any database write is.
