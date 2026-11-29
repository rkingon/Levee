---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# Write a paid vendor call's record even when its operation rolls back

Dispatch an internal operation for the record, as the system.

**Why:** That record is its own unit of work, so it's its own operation: authorized, scoped, audited. The audit rows are
correct, not noise.
