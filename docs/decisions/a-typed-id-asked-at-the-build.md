---
status: held
release: 0.12.0
from: a trial
---

# A typed id asked for at the Host's start, not the build

Held: no rule refuses it at the build. A versioned operation keyed by an id type that two roots share is refused as the
Host starts, by the context Levee's unit of work runs ([a root keyed by an id of its own type](a-roots-id-of-its-own-type.md)),
its message naming the roots and the typed id in Kernel that fixes it.

**Why:** which roots an id names is the finished EF model's: the mapped, non-owned aggregate roots of the context Levee
runs, each by the type of its single-column primary key. That model is built at run time, from `DbSet`s, `Entity<T>()`,
configurations applied from any assembly, `[Key]`, `HasKey`, keys found by convention and `Ignore`, and the build sees the
types, not which are mapped nor how each is keyed. A rule that read `OnModelCreating` would refuse some of those models and
miss others, a rule that can be walked around; and refusing a `Guid` outright would refuse a right one, a `Guid` that keys
one root, while two roots can share a typed id too. The start check reads the model itself, so it's never wrong, and every
test that starts the Host meets it.
