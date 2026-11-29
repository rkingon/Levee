---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# An authenticated caller with no subject becomes a principal the audit records as no one

A principal's subject is never blank: `Principal` refuses a null, empty or whitespace subject as it's made, with the fix
(an opaque id that names no one, a token's `sub`; no subject is no one, answered 401). The projections answer a principal
the Host made so `internal`, logged with the fix. `AnonymousPrincipal` and a named `SystemPrincipal` are unchanged.

**Why:** The audit keeps the subject as the principal carries it, and the dispatcher keys idempotency and a stream's
recheck on it, so a blank subject is a write attributed to no one and every caller without one the same caller.
Refused where it's made, no path (a Host, an MCP agent, a job restored, a test) can carry one to the dispatcher; it's the
Host's bug, so it's never answered as a caller to retry.
