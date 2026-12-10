---
bump: patch
---

## Levee.Cli
- **The brief and a new app's `AGENTS.md` no longer send an agent to Levee's repository** for a shape a page shows too
  little of: it reads the section whole and what it links, then names what's missing as Levee's gap.

## Docs
- **The pages no longer point at Levee's source:** the docs' Tool's files (broken links on the site), the Postgres
  fixture, the sample app's adapter and its test, LEVEE023's shared source.
- **Postgres & RLS: what a partition's write to a read-only partition table is answered:** an insert `scope.violation`,
  a tracked update or delete `store.stale`, a set-based one no row.
