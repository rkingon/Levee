---
status: built
release: 0.0.1-alpha.3
from: the maintainer
---

# Idempotency keys for retryable writes

A key is claimed in the write's own transaction, by caller and scope, so its first result commits with it, and an equal
request in flight waits for it. A result carrying a `[Secret]` isn't kept. Not for jobs, which run on the idempotency
their operation declares, nor MCP.

**Why:** A client that retries after a lost response would write twice; this came with the plan's retries. A key is an
application layer's promise, and replaying a secret would break the domain's "shown once".
