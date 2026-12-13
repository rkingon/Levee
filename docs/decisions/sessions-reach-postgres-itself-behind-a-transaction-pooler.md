---
status: open
release: next
from: the maintainer
---

# Sessions reach Postgres itself behind a transaction pooler

Open, slotted into [0.16.0](../roadmap.md#0160): an app can't keep `LISTEN` on a direct connection while its operations
go through PgBouncer in transaction mode, since the signal listener holds the app context's own connection, and nothing
tells Levee a login is pooled. `Postgres:Logins:<login>:PoolMode=Transaction` declares it, with the login's own `Host`
and `Port` where the pooler is; `AddLeveePostgres<TContext>(listen: ...)` hands the listener a data source of its own,
the context's when unset. A Host refuses to start holding a session on a declared transaction pool: its listener,
Oxbow's LISTEN without `PollOnly`, a drain's run where its queue is worked, sign-in's sweep and consents. Found by the
load tests, which keep every session direct by hand.

**Why:** through a transaction pool a session's state goes with the backend between transactions, silently: a listener
hears nothing, a session lock is left held on a backend another client is handed. A pooler can't be told from Postgres
on the wire, so the deployment declares it, and what would hold a session there is refused rather than guessed.
