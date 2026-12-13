---
status: built
release: next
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
nondeterministic collation, where the key would hold a child spelled `ACME` under acme's root. The Host's start refuses
any policy under Levee's name on what its role reaches that compares less exactly, and a schema the owner hasn't
upgraded. `UpgradeLeveeSchema()` moves each policy an earlier installer wrote (only where its name, command, roles,
dependencies and predicates are what the installer wrote), maps the parents again where the mapping kept another
spelling, and moves kept reads on where anything changed; running it again changes nothing. The proofs that read a
table's policy (an inbound root's, an OAuth grant's) recognise the exact predicate alone.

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
