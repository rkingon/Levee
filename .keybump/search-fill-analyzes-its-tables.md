---
bump: patch
---

## Levee.EntityFrameworkCore
- **A search's fill analyzes the tables it fills:** as they grow, and once more before the search is ready, on every path that
  fills, between batches and waiting for no lock; a migration replayed, `UpgradeLeveeSchema` and every `FillSearch` analyze a
  ready search whose tables outgrew their statistics. Writes to a searched table were left on plans made for its empty tables
  (a write 75 ms after a fill of 170,000 rows, 2.5 ms analyzed), and a write's statements over its postings and copies of words
  are restricted to what they join on, so plans cached while the tables were small stay on their indexes and a table searched
  from empty and loaded after stays fast too
  ([why](docs/decisions/search-fill-analyzes-its-tables.md)).
