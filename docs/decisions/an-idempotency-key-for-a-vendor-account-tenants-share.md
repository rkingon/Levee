---
status: open
release: next
from: a consumer
---

# An idempotency key for a vendor account several tenants share

Open, slotted into [0.11.0](../roadmap.md#0110): a send's idempotency key is namespaced by the scope it's sent in, so
one tenant's key can't name another's send at a vendor account they share.

**Why:** a key an app makes from its own ids is unique within a scope, not across scopes; tenants sending through one
vendor account could make the same key, and the vendor would answer the second with the first's result.
