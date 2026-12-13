---
status: built
release: 0.14.0
from: the maintainer
---

# A kept read's fill and a migration never wait on each other forever

Built: a call sent from inside another's handler or check waits on a lock at most 5s, or the session's own
`lock_timeout` where that's shorter, set in its transaction as its scope is, before anything it does locks. Past it, the
call is `store.contention`, `Unavailable` and transient, as a deadlock is; its sender's handler is answered that, and
returning it ends the sender's transaction and every lock it held. A fill of a read kept across scopes that sends a read
of the credential table it locked, with a migration queued for that table between them, is answered `store.contention`
once the read's bound passes; the migration then takes its lock and commits, and the read tried again reads past it. A
call nothing sent waits as its session does.

**Why:** a sender holds what it locked while it waits on the call it sent, in-process, where Postgres sees no deadlock.
A migration's exclusive lock queues behind the sender, the sent call's share lock queues behind the migration, and
nothing in Postgres ends it: a deploy's migration, and every read of the table behind it, held as long as the sender,
which is forever. Bounding the one wait no transaction behind it can end breaks the cycle; the others end once it does.

**Costs:** a sent call that waits past its bound on an ordinary lock (a row a long write holds) fails where it used to
wait, and is retried by whatever retries a transient error. Postgres times each lock asked for, so each wait is bounded,
not the call. The quota count keeps its own 5s whatever the session sets.

Not taken:
- **The sent read taking no lock the fill holds:** it's a transaction of its own, on a connection of its own, with its
  own scope and snapshot, sometimes on another database; any statement of it reading the table asks for a share lock,
  which Postgres queues behind the migration's whether or not Levee locks the table first.
- **Every unit bounded:** a call nothing sent closes no cycle Postgres can't see, and a bound there would fail a write
  that waits on another's commit today; a writer beside an operation (a billed send's record, an OAuth grant's tokens
  kept after their code was spent) waits as it did, since failing it loses what it records.
- **A bound longer than 5s from the session:** the bound is a ceiling; a session's own shorter `lock_timeout` is kept.
