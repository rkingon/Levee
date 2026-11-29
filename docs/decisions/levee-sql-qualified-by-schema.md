---
status: built
release: 0.0.1-alpha.1
from: app-b
---

# Levee's SQL qualified by schema

Every name in Levee's own SQL is qualified by its schema.

**Why:** Policies and grants that resolve through `search_path` hold only for the roles whose path happens to match.
