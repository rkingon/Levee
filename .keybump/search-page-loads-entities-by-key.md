---
bump: patch
---

## Levee.EntityFrameworkCore
- **A search reads its page's rows by key:** `SearchAsync` takes the page's keys (the filters applied before it's taken, so
  `Truncated` stays exact on an empty page), then reads those rows by key through the same query, in the search's order. A
  searched entity with an auto-included collection or an owned one (`OwnsMany`) is searched (its search failed to
  translate), its filters, tracking and tags kept, and the policy holding, on both reads. `IgnoreAutoIncludes` is taken.
  A row deleted or no longer kept between the two reads is left out, never returned as it was.
