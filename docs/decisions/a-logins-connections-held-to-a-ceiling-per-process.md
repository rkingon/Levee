---
status: built
release: 0.12.2
from: a consumer
---

# A production database's connection budget blown: Levee's pools for a login, each up to Npgsql's 100, in every replica

Built: `Postgres:Logins:<login>:MaxConnections`, read by `LeveeDataSource.Create`, holds a Host's process to that many of
the login's connections. Npgsql bounds a pool, not a login, so the login's two pools split it: one connection is kept
for Levee's writes beside an operation (a billed send's record), which an operation holding its own still reaches, and
the operations' pool has the rest. The least is 3, for work that holds one connection while it takes another (a Host's
signal listener); the identity login's is 4 where third-party clients consent, since sign-in's sweep holds one for its run
while it takes another, as a consent does for its turn, and a Host whose identity pool is under three beneath a ceiling
is refused as it starts. A connection is counted, and judged for TLS, as the data source's that made it, never by its settings: two pools
of identical settings are two. Across the Host's holders of the login (its contexts, sign-in's store, Oxbow's, each
drain's, a data source chosen per call), the start refuses two data sources of one login, and an operation, a separate context or
the signal listener given a second is refused before it connects: the login's data source is made once and handed to each. Unpooled, or given a host list
(a pool per host), a data source with a ceiling is refused as it's made. Unset, nothing changes.
[A login's connections](../postgres.md#a-logins-connections) has the shape.

**Why:** a ceiling a process can exceed isn't one. Npgsql gives a pool no way to share a budget with another, or to say
when a data source has been disposed, so a budget held inside `Create` across the process could never give back a
disposed source's share: a Tool that makes its data source again, or a test's second Host, would be refused for good.
The Host is where Levee already holds every data source it's handed (verified TLS), so the ceiling is held there.

Not here: a drain given `o.ConnectionString`, and a context given a connection string, which `Create` doesn't make; a
Tool's data sources, which no start holds; the server's own `max_connections` across processes.
