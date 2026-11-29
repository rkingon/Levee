---
status: built
release: 0.0.1-alpha.4.1
from: a trial
---

# The isolation helpers quote what they're given

A table (or schema.table) and column are passed as the model maps them and quoted; a name of anything but letters,
digits and underscores is refused with a `Fix:`, not escaped, and a name already quoted is refused: one shape.

**Why:** `EnableScopeIsolation("Invoices", "TenantId")`, with EF's default names, failed with Postgres's `column
"tenantid" does not exist`, so a trial's agent renamed every column to snake_case. A name isn't escaped because the same
name is written into a string literal and a dollar-quoted block too.
