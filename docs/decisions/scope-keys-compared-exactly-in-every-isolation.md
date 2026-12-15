---
status: built
release: 0.15.0
from: an audit
---

# A scope key compared exactly in every isolation

Built: every isolation compares its key with the owner column's own text, byte for byte, under `"C"`, whatever the
column's type: one scope's, a partition's, a partition's read-only rows and a parent's, installed by hand or declared by a
mapping (`HasScopeIsolation`, a module's included). `01` is no key of `1`'s rows, a uuid upper case or in braces none of
its canonical one's, and text a case-insensitive collation takes as one value is two keys. The installers take no column
type (the third argument is `schema`, which LEVEE189 holds to its name), refuse a column whose text isn't one spelling of
each value (only text, varchar, uuid and the integers hold a key), and each takes the place of Levee's own policies on its
table. Founding judges a partition by the same key, its rows and the parent mapping alike; the mapping holds each
partition as its table spells it, a rename that changes only its case included. A child stays held to its root: the key
between them compares the scopes as their columns do, so `HoldChildToRoot` and the start refuse a scope column under a
nondeterministic collation, where the key would hold a child spelled `ACME` under acme's root, and the start refuses a key
whose index compares the scope by an operator class of the app's (the root's id by one isn't, where the id isn't the scope),
its fix that index rebuilt with the column's own. The Host's start refuses any policy under Levee's name on what its role reaches that compares less
exactly, a partition's or parent's write policy whose read is gone (naming the installer that puts both back), and a
schema the owner hasn't upgraded. `UpgradeLeveeSchema()` moves each policy an earlier installer wrote on a key's column
(only where its name, command, roles, dependencies and predicates are what the installer wrote, an integer's key cast to
any of the integers included, as 0.14.0's `columnType` let it), maps the parents again where the mapping kept another
spelling, and moves kept reads on where anything changed; running it again changes nothing. A policy keyed by a column of
no key's type (a `numeric`) is left as it was and named at start with the migration that moves it: the policy dropped,
the column altered to a key's type, the installer again. The proofs that read a table's policy (an inbound root's, an
OAuth grant's) recognise the exact predicate alone. 0.14 and 0.15 don't run side by side: a 0.14 process refuses the
upgraded policy as it proves a table again, so the old release stops before the upgrade runs.

Kept: a parent named in a request, at a parent's level or by the platform, is read as its column spells it (0.13.0's
`07` for organization 7), then checked against memberships kept in that spelling: what's pinned, and compared, is the
column's own text.

**Why:** isolation is Levee's promise by construction; one that holds only while nothing spells a key differently isn't,
and an upgrade that changes installed policies is cheaper before 1.0 than after.

Not taken:
- **The key cast to the column's type, checked canonical beside it**, so an index on the column answers the policy: the
  predicate's `levee_platform() or` already keeps any index from answering it, and a cast refuses a key that isn't the
  type's value instead of reading nothing.
- **Rewriting every policy under Levee's name on upgrade:** one written by hand may hold more than the installer's, and
  the start names it instead, its Fix the installer again.
