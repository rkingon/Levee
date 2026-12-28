---
bump: patch
---

## Upgrading
- **Oxbow 1.2.2:** an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` in its own
  `Directory.Packages.props` pins 1.2.2, which `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. Oxbow's schema
  and the notifications it sends are unchanged, so a Host on 1.2.1 works the queue beside one on 1.2.2.

## Levee.Oxbow
- **A job an operation enqueues starts as soon as the operation commits (Oxbow 1.2.2):** a busy queue no longer leaves it
  waiting up to a second for the queue's poll (`FetchPollInterval`). The cost is the enqueueing write's: every job it
  enqueues (`IJobs.EnqueueAsync`, `StartAsync`) now sends its NOTIFY in the operation's transaction, a round trip of its
  own, where 1.2.1 sent one a queue a tenth of a second from each process; and Postgres commits notifying transactions
  one at a time, so many enqueueing writes at once commit more slowly
  ([Oxbow's measurement](https://github.com/rkingon/Oxbow/blob/v1.2.2/docs/benchmarks.md#reading-them)). A write that
  enqueues nothing pays nothing, and a vendor's delivery, whose job `Levee.Inbound` inserts in SQL, waits for the poll
  as before.
