---
bump: patch
---

## Repository
- **An installation of 0.12.0 is upgraded in the tests:** its `db schema --jobs`, `db grants` and `db drain` as the 0.12.0 CLI
  prints them, upgraded twice and granted, are what 0.12.1 installs. 0.12.1 changes no SQL.
