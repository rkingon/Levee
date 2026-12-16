---
status: open
release: 0.16.0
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

**Why:** the policy is on every scoped table of every app, and its cost grows with the rows of a tenant one statement
reads, the one number an app can't hold down.
