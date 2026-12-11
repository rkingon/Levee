---
bump: patch
---

## Repository
- The development-CA stand-in example's test issues its certificate within its authority's own validity, so it no longer
  fails when the clock crosses a second between the two.
