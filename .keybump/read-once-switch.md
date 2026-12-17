---
bump: major
---

## Upgrading
- **Every reader of the database on 0.17.2 first:** each Host, worker and the image a rollback would deploy runs 0.17.2
  before the 0.18 owner's migration runs. The migration moves the tables' policies to a form 0.17.2 reads and 0.17.0 doesn't:
  on a moved database a 0.17.0 Host refuses its own tables at its start, and one already running fails closed where it
  reads a table's policy, binding a sealed row, an OAuth grant or a child to its root, while what reads none (a consent
  begun) still runs. No Tool can see the fleet, so this is the deployment's to hold.
- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it moves each policy one of Levee's
  installers wrote (0.15.0 to 0.17.2) to read each of Levee's calls once a statement, in the migration's transaction, so a
  failure leaves every policy as it was (applied as a script, `psql -1 -v ON_ERROR_STOP=1`, never statement by statement). The
  move is the catalog's, no row rewritten, but altering a policy takes its table's `ACCESS EXCLUSIVE` lock until the
  migration commits: each table with a policy of Levee's waits for the transactions reading it and holds back the ones after
  it until then, so run it where a pause of the app's reads is fine, with a `lock_timeout` where a long reader could hold it.
  A policy of the app's own under Levee's name is left as it is, unless it's exactly what an installer of Levee's wrote: that one
  is moved too, admitting what it did. From 0.17.0 or 0.17.1, the same migration fills the
  ledgers' keys too, computing each once ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172)).
- **A child read through its root is compared as Postgres stores both policies, no longer as they print:** a policy of the
  app's that reads a column's type (`tenant > 0`, `pg_typeof(tenant)`) over a child's scope column of another type than its
  root's (a bigint under an integer) is now two policies, which 0.17.1 and 0.17.2 held where they printed alike; the Host
  refuses to start, naming the policy and the types to move. Fix: in a migration, drop the child's policies, move its
  column to the root's type and make them again, or write the app's policy so it reads each column's text.
- **A child replayed from SQL a 0.17 CLI printed** (`dotnet levee db isolate`, pasted into a migration) under a root this
  release installed is refused at the start until the release's `UpgradeLeveeSchema()` migration, later in the chain,
  moves it with the rest.

## Levee.EntityFrameworkCore
- **Each of Levee's calls in a policy is read once a statement:** every installer (`EnableScopeIsolation`,
  `EnableScopePartitionIsolation`, `EnableDeclaredIsolation`, `EnableScopePartitionReadOnly`, `EnableScopeParentIsolation`,
  `ShareAcrossScopes`, `EnablePlatformOnly`, `EnableScopeHolderIsolation`, and `dotnet levee db isolate`, `share`,
  `platform`), and Levee's own records' policies, put each call in a scalar subquery Postgres evaluates once a statement:
  a count of one tenant's 100,000 rows took about a third of the time it did, and one the policy alone narrows about a
  quarter ([the decision](docs/decisions/the-scope-policy-read-once-a-statement.md)).
- **A row refused by row-level security is `scope.violation` whatever language the server speaks:** told by the routine
  Postgres names (`ExecWithCheckOptions`), never the message's English text, so a server whose `lc_messages` isn't English
  answers a write outside its scope as one, and a ledger's refusal of another scope's key with it. An EXECUTE never
  granted, or a refusal of Levee's own functions, stays the deployment's unclassified error.
- **The ledgers' keys are filled once a row:** an upgrade from 0.17.0 or 0.17.1 computes each idempotency key's and once
  marker's keys by their triggers alone, where it computed each twice.
- **A session with `standard_conforming_strings` off** reads Levee's SQL as one with it on: a founding's probe takes a
  partition holding `_`, `%` or `\` as written, and the start's and the grants' reach of the runtime role hold a schema
  named `pgx` as any other, where a plain literal's backslash had been eaten.

## Docs
- **[Postgres](docs/postgres.md#setup-as-the-owner):** each of Levee's calls read once a statement, and what the upgrade moves.
- **[Aggregates](docs/aggregates.md):** a child's policies compared with its root's as Postgres stores them.
