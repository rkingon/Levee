---
status: open
release: 0.17.1
from: the maintainer
---

# The scope's policy read once a statement, not once a row

Open: a scoped table's policy (`levee_platform() or <key> = nullif(levee_scope(), '')`) is inlined into the statement, so
Postgres evaluates the scope's settings again for each row it filters. With the tenant in the statement's own `where`, the
index finds that tenant's rows and the policy is a filter over each of them; a point read doesn't notice, a statement
over many of one tenant's rows does. [The load run](../benchmarks.md#load-results) counted one tenant's 100,000 rows in
14.1 ms as the app role and 2.9 ms as the owner, the same statement in the same transaction, about 0.1 µs a row; at
1,000 rows a tenant, one worker over a million rows, the two were within 0.12 ms.

A separate experiment, by hand in `psql` on the same server, put each call in a scalar subquery
(`(select levee_platform())`, `(select nullif(levee_scope(), ''))`), which Postgres evaluates once a statement, as the
parent's policy already reads `(select levee_parent())`. Over a million rows of 10 tenants, one tenant's count took
6.6 ms rather than 19.4 ms, and a count with no `where tenant`, the policy alone narrowing it, 26 ms rather than 117 ms.

Not changed with the load tests: the policy's text is a contract. What it holds to be done before it's built:

- `LeveeSchema`'s installers write the new predicate, keeping the key's exact comparison (`Keyed`: its own text, byte for
  byte).
- What reads a policy back recognises it: `InboundRoots`, which tells a table's isolation from it at start, and
  `levee_oauth_grant_kind`, which matches it before a grant's operations act on a table.
- An installed database moves to it through `UpgradeLeveeSchema`, as `ExactKeys` moved the key's comparison: only a
  policy that's exactly what an installer of Levee's wrote, the app's own left as it is, a second run changing nothing.
- Fresh and upgraded installations both, proven as the least-privilege role: each tenant's reads and writes still kept
  to its own rows.

Staged, so no Host reads a policy it can't prove. 0.17.1 ships the readers: `TableIsolation` (`InboundRoots`, a sealed
row's handover, a plan's tables, the start's exact keys and holders), `levee_oauth_grant_kind` and the start's
comparison of an aggregate's child with its root each accept a policy in today's form or the read-once form, each policy
whole in one or the other; `levee_scope_parents_unheld` each expression of a write policy in either, since each alone
admits the platform alone; no installer writes it and no upgrade moves to it. 0.17.2 mends two of them:
`levee_oauth_grant_kind` proves a table's holder policy whole, as `TableIsolation` does, where it had taken any
expression over Levee's two holder functions; and the start compares a child's policies with its root's as Postgres
stores them too, a column its number, where renaming the printed text alone misread a key column named `text` or
`nullif`. No
installer writes the read-once form in 0.17.2 either: a 0.17.0 Host, restarted on a switched database, would refuse its
own tables, its readers knowing one form. 0.18's Tool switches, once 0.17.2 Hosts are what's deployed; the
oldest Host it starts beside is set by a trial of each published Host against a switched database, through its start and
a runtime proof (a sealed row's handover, an OAuth grant, a child under its root, its key column named `text` or
`nullif`). Its installers write one form, and `UpgradeLeveeSchema` moves every policy of Levee's in an installation in
one transaction: a child and its root are compared node for node, so a pair in two forms is refused at the start.

The read-once form, schema `public` shown, each call of Levee's in its own scalar subquery:

- A key's: `(select public.levee_platform()) or (<column>)::text operator(pg_catalog.=) (select nullif(<key>, '')) collate pg_catalog."C"`,
  the key `public.levee_scope()`, `split_part(public.levee_scope(), ':', 1)` or `public.levee_parent()` (bare: the
  subquery is the whole key).
- A holder's: `(select public.levee_holders_any()) or <column> is null or` the key's comparison with `public.levee_holder()`.
- A write the platform's alone (`levee_*_write`, `levee_platform_only`): `(select public.levee_platform())`. A policy for
  every command is read by a select too, so a bare call there would still run once a row.

PostgreSQL 16 and 17 print it alike, a text column's as
`(( SELECT levee_platform() AS levee_platform) OR (tenant = (( SELECT NULLIF(levee_scope(), ''::text) AS "nullif") COLLATE "C")))`,
and plan each subquery as an InitPlan evaluated once a statement, the filter reading its result:
`Filter: ((InitPlan 1).col1 OR (tenant = ((InitPlan 2).col1)::text))`. Measured as the app's role with Levee's own
`levee_scope()` and `levee_platform()` over a million rows of 10 tenants, the median of nine runs:

| statement | 17, today's | 17, read once | 16, today's | 16, read once |
| --- | --- | --- | --- | --- |
| one tenant's count, `where tenant` | 35.4 ms | 15.1 ms | 28.8 ms | 14.6 ms |
| a count, the policy alone narrowing it | 134.1 ms | 32.9 ms | 122.6 ms | 32.6 ms |
| a point read by id | 0.07 ms | 0.09 ms | 0.04 ms | 0.04 ms |

**Why:** the policy is on every scoped table of every app, and its cost grows with the rows of a tenant one statement
reads, the one number an app can't hold down.
