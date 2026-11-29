---
status: built
release: 0.0.1-alpha.5
from: the maintainer
---

# A part of an aggregate that needs a table of its own

A child row, in one strict shape, with every other shape refused at start as Levee's other allow-lists are: an ordinary
entity (`HasMany`, not `OwnsMany`) on a table of its own, in one collection of one root, its required key to the root's
primary key deleted with it, keyed by one column, auto-included, navigating to nothing but its root and referred to by
nothing. A change to a child is a write of its root's row, once per aggregate per save, and whether the aggregate was
loaded whole is read from the store under the root's lock.

**Why:** JSON had become the shape every part took, and a part in a JSON column gets no unique constraint, no index and
no foreign key, so a team's one membership per email lived in a handler. Refused: a grandchild, a link table, a split or
shared table, inheritance, an owned type, a second collection or second root, a cascade or set-null key of the child's
own, an entity deleted with a root the root doesn't hold; each shape that broke the general design is a test that it's
refused. Before EF writes, the unit of work writes each root whose children alone changed (`set id = id where id = @id
and xmin = @read`, its new `xmin` carried back as the original, so EF neither writes it again nor finds it moved) and
locks each root EF itself writes (`for update`, the same `where`), in one order (table, then key), so a stale aggregate
writes none of its rows and two saves over the same two aggregates can't deadlock. Who writes the root isn't predicted:
a second review found each prediction from EF's metadata (an entry's state, then each property's save behavior) wrong
for another mapping, the way alpha.3's walk died, so the database decides: each root holding children is locked first at
its version, EF writes, and the unit of work writes the root only if its row's physical version (`ctid`) didn't move,
setting a column of its own, never an identity key. A tracked root doesn't prove its children are all there (a filtered
or partial include, a subset loaded by hand, a child attached), so the proof is the store's: every child row's `xmin` is
its concurrency token, as a root's is, and under the root's lock the table's (key, version) set for its children, a
deleted root's too, must be the tracked one. Comparing values instead had an operation conflict with its own write
wherever the table keeps a value otherwise than written (a `numeric` rounding, microseconds, a converter). Each child
must have been tracked as a query read it (EF's own `FromQuery`) or as the operation wrote it, never attached, updated,
given a state by hand or attached again after the tracker was cleared.

The error contract splits by which way the sets differ. A child not read by a query, or a row the table holds that the
context never loaded, is a bug in how the aggregate was loaded, answered `internal`: a fresh call runs the same code and
would fail the same way, so `store.stale` would have it retried forever (a concurrent insert through a unit of work
moves the root's version and fails at its lock first; a raw SQL insert is the bypass). A child tracked that the table no
longer holds, or one at another version, is concurrency, `store.stale`, and a fresh call succeeds. A fifth review found
a row never loaded that was concurrency after all: the root reloaded after another operation added a child
(`Entry(root).Reload()` moves the root's version, not its collection), or the children read before the root. So each
child is noted with the root's version as it was read, and each root with the version it was taken at; a row never
loaded is `internal` only when what the operation holds was read at the root's version it's held to, and `store.stale`
otherwise. An `internal` Levee knows the same call meets every time is answered not transient (the problem says so), so
no client or job loops on it. The audit keeps a child as the table's row, as it was under the lock and as it reads back
after EF wrote, each column as Postgres renders it (`to_jsonb`) and changed when that rendering is: reading through .NET
turned an enum into its CLR number, merged two intervals .NET reads as one span, failed on an array holding a null and
saw an unchanged map as changed, and a converter needn't be its own inverse. It's jsonb, not text, so numbers stay
numbers, arrays and composites structured, a SQL null null, and a map in any key order compares as one; `json` columns
are kept as their text, since `to_jsonb` refuses an escaped NUL and folds a repeated key; a marked column's value is
never selected by the audit's queries, nor anything made of it (of a changed row, Postgres keeps its rendering for the
transaction under the root's lock and answers only whether it differs after EF writes: a digest would leave the database
too, and a four-digit PIN has ten thousand), and a marked key is refused, since the audit names rows by their keys. A write of the root that takes no
row while the row hasn't moved (a trigger dropping it) fails the save. A root holding no children runs none of this.
Roots holding children and their children are keyed by a Guid, a number, text or a typed id over one, the keys every
save orders, reads and compares alike; another is refused at start, and so is a root holding children whose key column
the audit can't name it by (text, or a Guid kept as text), whose children's history would be kept under no aggregate. The order roots are taken in is total within a save
(schema and table ordinally, then key as Postgres orders it); each root is judged on its own child rows, so a root of
the same save read otherwise doesn't make another's partial load read as stale, which a retry would loop on; across an operation's flushes earlier locks stay held, so two operations
flushing the same aggregates in opposite orders can deadlock, which Postgres breaks and Levee answers
`store.contention`, to be tried again: ordering a whole transaction would mean taking every root before the first flush,
which nothing can know. Refused rather than handled, since proving it safe would cost more than it's worth: a JSON or
optional complex type on a child (a list of values there is child rows of the root), a root with children keyed by more
than one column, a save another interceptor suppressed, and a set-based write through a projection whose setters name a
child or no entity (one naming the root's own columns is allowed). A child changed apart from its root, moved to another
root, or written set-based is refused; a child carries its root's scope, held by a key over both and the root's own
policy, checked at start, so a whole-looking aggregate can't be missing rows a policy hid. This holds where [the
change-tracker walk](concurrency-on-by-default-at-the-aggregate.md) didn't: the walk inferred a root from a freely
mapped graph, so every mapping EF allows was a way around it; here a child is found by one foreign key in a shape the
model is held to, the root's write comes before anything else and in one order, and whether it was loaded whole is read
from the store rather than inferred from the tracker. What a save interceptor changed after Levee's took the save was
the one callback the tracker's events didn't hear (a property set raises none), so one registered after Levee's is
refused at start, and one before is seen like the handler's change. Owned types stay refused: an owned type is EF's
half-entity (a shadow key composed with its owner's, its owner's table by default, rules of its own for what's loaded,
tracked and deleted), which is how a key on one escaped the cascade check before; an ordinary entity is mapped, indexed
and migrated like any table, and Levee holds its shape itself. JSON complex types stay for a value with no constraint of
its own (an address), and the guidance leads with child rows.
