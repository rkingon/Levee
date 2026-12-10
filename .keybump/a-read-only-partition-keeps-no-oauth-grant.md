---
bump: patch
---

## Levee.EntityFrameworkCore
- **A connection's OAuth grant on a partition's read-only table is refused naming it:** the platform writes those rows and
  a grant is never the platform's, so none is kept there. The refusal said only that the table wasn't isolated.
