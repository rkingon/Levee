---
bump: minor
---

## Levee.EntityFrameworkCore
- **A login behind a pooler in transaction mode:** `Postgres:Logins:<login>:Host` and `:Port` say where a login is
  reached when it isn't `Postgres:Host` (the pooler), and `Postgres:Logins:<login>:PoolMode=Transaction` declares the
  pooler; its pools then leave the reset on close to it.
- **`AddLeveePostgres<TContext>(listen: ...)`:** change signals are listened for on a data source of the app's own,
  reaching Postgres itself, while the operations go through the pooler; unset, on the context's connection as before.
  The listener is held to its login's ceiling (a second data source of the login's refused at start naming each holder,
  the listener among them), judged for TLS and probed for readiness on its own. A Host that declares
  a subscription and would listen on a declared transaction pool is refused at start
  ([behind a pooler](docs/deploying.md#behind-a-pooler)).

## Levee.Oxbow
- **Refused at start on a declared transaction pool:** Oxbow working a queue on it without `o.PollOnly`, and a drain on
  it where the process works the drain's queue.

## Levee.Identity
- **Refused at start on a declared transaction pool:** sign-in's login, whose sweep and consents hold session locks.
