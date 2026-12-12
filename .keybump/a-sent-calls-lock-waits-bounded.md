---
bump: patch
---

## Upgrading
- **A call sent from inside another's handler or check waits on a lock at most 5s** (or the session's shorter
  `lock_timeout`), then fails `store.contention`, transient, where it used to wait. A call nothing sent waits as before.

## Levee.EntityFrameworkCore
- **A kept read's fill and a migration never wait on each other forever:** a call sent from inside another's handler or
  check bounds its lock waits at 5s, or the session's own shorter `lock_timeout`. A fill that sends a read of the
  credential table it locked, with a migration queued for that table between them, is answered `store.contention` once
  the read's bound passes, where all three waited forever; the migration then commits. See
  [the decision](docs/decisions/a-fill-and-a-migration-never-wait-on-each-other.md).

## Docs
- **[Postgres](docs/postgres.md#per-operation):** a sent call's lock waits, bounded, and why.
