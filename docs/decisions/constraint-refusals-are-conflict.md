---
status: built
release: 0.0.1-alpha.1
from: app-b
---

# Constraint and trigger refusals are `Conflict`, not `internal`

A constraint's or a trigger's refusal is answered `Conflict`.

**Why:** `internal` is transient: a job would retry what can never succeed.
