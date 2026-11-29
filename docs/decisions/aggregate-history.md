---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# Who changed an aggregate, read back (`IAggregateHistory`)

Each audit record names the aggregates its write saved, a row each in `levee_audit_aggregate`, written as the unit
commits, after its last save. `IAggregateHistory` reads them in the operation's own transaction, so row-level security
scopes it, and answers who (the subject), when and through which operation, not the input. It's Application's to take,
as every port of Levee's is (LEVEE012).

**Why:** Who changed a record, and when, is something every app is asked for, and `levee_audit` recorded it, but
nothing read it per aggregate: both of a trial's agents built it themselves, twice (a table of their own, a `LIKE` over the
audit's input behind a port). What a save wrote is fixed as EF begins writing it: the roots then added, changed or
deleted, each held by EF's row count since a root's version is a concurrency token; a versioned operation is held at the
same point. A change EF sends nothing for (a property it doesn't write after an insert) comes back at the version it
left, so it's no write. Two audits found the change tracker's evidence fakeable by save callbacks (a root attached at a
version, re-added, deleted and let go), so the language is narrowed rather than checked further: from then until the
save ends, a callback that tracks a root or moves one's state fails the unit, and so does a flush inside the save. A
third found what's left (an interceptor that suppresses the save, accepts its changes itself or clears the tracker); a
database trigger per root would see past those, but alpha.3 built triggers and took them out, so Levee takes ABP's and
Envers' line instead: history is what the unit of work's saves wrote through EF, and what stops EF's account and the
database's agreeing is outside it, named in the trust model.

An aggregate is named by the relation its table resolves to in the operation's session, as EF's statements did, and its
key as stored; only a key of one uuid or integer column is named, since those compare exactly as text, where a
composite, `bytea`, `numeric` or `citext` key would lose the database's equality and a natural key (an email) would leak
into an append-only record. Levee's ids are UUIDv7s from `context.NewId()`, so that's the conventional shape; an integer
key is still the app's to keep a surrogate. A row per aggregate, keyed by text, rather than a `jsonb` array on the
record: row-level security applies the scope before any qual that isn't leakproof, and `jsonb`'s containment isn't, so
the runtime role's read could use no index; text equality is. The root is found by the id's type, the lookup
`IVersionedOperation<TId>` uses, refused with its fix. The input isn't answered because a result is typed and the
audit's input is redacted JSON. A set-based write runs past the unit of work and isn't named, as it isn't held to a
version. History is keyed by the stored schema and table: a migration that renames a root's table strands its history
under the old name, and a table made under a name used before inherits that one's. `levee_audit_write` gained a
six-argument form; the five-argument one stays, writing no aggregates, so an app from before alpha.5 keeps auditing
while its installation is upgraded. Neither is `PUBLIC`'s: they run as the owner.
