---
status: built
release: 0.9.0
from: an audit
---

# A retried write whose operation sends another that commits on its own

Built: a write claimed under a key (a caller's, or a process step's) keeps each write its handler sends, which commits on
its own, under a key of its own: made of the parent's key, the scope it ran in, the child operation and its place among
the parent's sends of it, so two sends of one operation are two children. A retry after the parent rolled back is answered,
in each place, what an earlier attempt's send there committed, its handler not run again; a place no earlier attempt
reached runs. The child's key is kept as long as its parent's, released with a process's or a delivery's keys, sealed as
theirs are, and names a unit separator no caller's key may hold. A child sent with a key of its own keeps it. A job's
operation, run again by Oxbow with no key, sends its children again, as before.

The cost: a child is matched by its place, not by its intent. A handler whose sends branch on something that changes
between attempts (a time, a read that moved) is answered, in a place, what an earlier attempt's send committed there,
whatever this attempt meant to send; one that sends fewer is answered by the first places, one that sends more runs the
rest. Keep what a keyed write sends a function of its input, as a step's is.

**Why:** A key holds a write's own transaction, so a retry after it rolled back finds no key, and runs it again; an
operation it sent that committed on its own (a record kept whatever the first does) ran again with it. Its input can't
name it: a retry builds it anew (`context.NewId()`, `context.Now`), so keyed by what it is, as a step's write is, every
retry would write again.
