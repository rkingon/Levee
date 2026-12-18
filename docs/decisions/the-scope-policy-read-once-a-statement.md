---
status: built
release: 0.18.0
from: the maintainer
---

# The scope's policy read once a statement, not once a row

Built: each of Levee's calls in a policy is in a scalar subquery, which Postgres evaluates once a statement, where the bare
call it replaced was evaluated again for each row the policy filters. With the tenant in the statement's own `where`, the
index finds that tenant's rows and the policy is a filter over each of them; a point read doesn't notice, a statement over
many of one tenant's rows does, and one the policy alone narrows most. [The load run](../benchmarks.md#load-results)
counted one tenant's 100,000 rows in 14.1 ms as the app role and 2.9 ms as the owner, about 0.1 µs a row spent reading the
scope again.

The read-once form, schema `public` shown:

- A key's: `(select public.levee_platform()) or (<column>)::text operator(pg_catalog.=) (select nullif(<key>, '')) collate pg_catalog."C"`,
  the key `public.levee_scope()`, `split_part(public.levee_scope(), ':', 1)` or `public.levee_parent()` (the subquery the
  whole key, a parent's too, where its installer had read `levee_parent()` alone in one).
- A holder's: `(select public.levee_holders_any()) or <column> is null or` the key's comparison with `public.levee_holder()`.
- A write the platform's alone (`levee_*_write`, `levee_platform_only`): `(select public.levee_platform())`. A policy for
  every command is read by a select too, so a bare call there would still run once a row.

PostgreSQL 16 and 17 print it alike, a text column's as
`(( SELECT levee_platform() AS levee_platform) OR (tenant = (( SELECT NULLIF(levee_scope(), ''::text) AS "nullif") COLLATE "C")))`,
and plan each subquery as an InitPlan, the filter reading its result:
`Filter: ((InitPlan 1).col1 OR (tenant = ((InitPlan 2).col1)::text))`.

## What writes it, and what moves to it

Every policy Levee writes:

- **On an app's table, by its installers:** `levee_scope` (`EnableScopeIsolation`, `EnableScopePartitionIsolation`,
  `EnableDeclaredIsolation`), `levee_partition_read`/`_write` (`EnableScopePartitionReadOnly`, and `Levee.Plans`' tables
  through it), `levee_parent_read`/`_write` (`EnableScopeParentIsolation`), `levee_shared_write` (`ShareAcrossScopes`;
  `levee_shared_read` is `true`, no call), `levee_platform_only` (`EnablePlatformOnly`) and the restrictive `levee_holder`
  (`EnableScopeHolderIsolation`); `dotnet levee db isolate`, `share` and `platform` print the same. 0.15.0's move of a key
  compared through a cast writes the new form directly.
- **On Levee's own records**, made again by every upgrade: the audit's three tables' `levee_scope` and
  `levee_audit_insert`, a billed send's read, insert and update, an idempotency key's, a once marker's four; and, by the
  grants, the restrictive `levee_holder_reads` on the audit, the billed sends and the once markers, to the runtime role.
- **Not moved, reading no call of Levee's apart from a row:** the drains' and the jobs role's (`true`), Oxbow's enqueuer's
  (its row's own transaction against `pg_current_xact_id()`, Postgres's, and its admission of each row).
  `Levee.Identity`, `Levee.Inbound`, `Levee.Invitations`, `Levee.Webhooks`, `Levee.ApiAccess` and `Levee.Events` keep their
  tables behind functions, under no policy.

`UpgradeLeveeSchema` moves an installed database in the same transaction as the rest of the upgrade (one migration):
`levee_policies_read_once()` moves each policy that is exactly what an installer of 0.15.0 to 0.17.2 wrote, its name,
table, command, permissiveness and roles (every role; the holder reads' the runtime role alone), its dependencies (this
schema's functions, exactly the installer's, and its own table's one column, of a key's type) and both predicates printed as
that installer's are for the column's type. Each table is locked, as altering its policy locks it, before the policy is read
again and moved, so an owner's change committed meanwhile isn't overwritten. Anything else is the app's and is left byte for
byte: an extra condition, a role of its own, an operator, cast or function of its own (another installation's
`levee_platform()` among them), a check that isn't its using, a numeric column. A policy written by hand exactly as an
installer writes it can't be told from one, and is moved; what it admits is the same. A second run moves nothing. 0.15.0's
own move of a key compared through a cast takes the same lock and reads its policy again before it moves it.

The readers have proven either form, each policy whole in one, since 0.17.1 (0.17.2 mended two of them), and still do:
`TableIsolation` (a delivery's roots, a sealed row's handover, a plan's tables, the start's exact keys and holders),
`levee_oauth_grant_kind`, `levee_scope_parents_unheld`, a founding's probe. A child is compared with its root as Postgres
stores their policies, node for node, so a pair in two forms is refused at the start: the move is one transaction, and a
child replayed later from SQL a 0.17 CLI printed, under a root 0.18 installed, stays refused until the next
`UpgradeLeveeSchema` moves it.

## The rollout

A Host reads its tables' policies as it starts and as it binds a sealed row, an OAuth grant or a child to its root. Every
reader of the database, each Host, worker and the image a rollback would deploy, runs 0.17.2 before the 0.18 owner's
migration runs; a 0.17.0 Host refuses its own tables on a switched database, and the director's trial of each published
Host against one, from its unswitched baseline, records what each does. No Tool guard can see the fleet, so it's a
deployment's prerequisite, in the release's upgrade notes.

## Measured

As the app's role, over a million rows of 10 tenants, `levee_scope()` and `levee_platform()` Levee's own, the median of
nine runs, the table isolated by 0.17.2's published CLI and by 0.18's installer (the same machine, others' test runs
beside it):

| statement | 17, 0.17.2's | 17, 0.18's | 16, 0.17.2's | 16, 0.18's |
| --- | --- | --- | --- | --- |
| one tenant's count, `where tenant` | 31.4 ms | 9.7 ms | 33.6 ms | 10.6 ms |
| a count, the policy alone narrowing it | 326.9 ms | 86.8 ms | 345.2 ms | 78.9 ms |
| a point read by id | 0.07 ms | 0.09 ms | 0.05 ms | 0.08 ms |

The upgrade, PostgreSQL 17 on the same machine:

- **From 0.17.2**, with eight tables of a million rows each isolated by its CLI (1.5 GB): the whole upgrade took 0.25 s,
  a second run of it 0.22 s, and moving one policy alone 12 ms. The move is the catalog's, no row read or rewritten, but
  each table altered is held `ACCESS EXCLUSIVE` until the migration commits.
- **From 0.17.0 or 0.17.1**, the upgrade fills each ledger's keys (0.17.2's change) by an update the keys' triggers
  compute: each row's two digests evaluated once (`levee_holder_key` and `levee_ledger_key` calls, one each a row, where
  0.17.2's fill computed each in the update and again in its trigger). Over 300,000 idempotency keys the update took
  2.5 to 2.9 s computing each once, 4.5 to 8.3 s computing each twice (three runs of each, in turn). The whole upgrade of
  a million idempotency keys and a million once markers from 0.17.1 (736 MB) took 1,017 s, 0.17.2's 1,303 s, on a machine
  other test runs held at a load of 50 to 75: the fill and the keys' rebuild hold both ledgers, reads too, until the commit.

**Why:** the policy is on every scoped table of every app, and its cost grows with the rows of a tenant one statement
reads, the one number an app can't hold down.
