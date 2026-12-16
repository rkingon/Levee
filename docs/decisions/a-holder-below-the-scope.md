---
status: built
release: 0.17.0
from: the maintainer
---

# A holder below the scope: one agent's rows and credentials kept from its siblings in a project

The first of three steps 0.17 shipped together. Where this one says what waits "until the holder is carried further", it
describes a state no release shipped: kept reads, keys, records, jobs and credentials carry the holder by
[a holder carried wherever the scope goes](a-holder-carried-wherever-the-scope-goes.md), and a vendor's delivery binds a
held root by [a vendor's delivery bound to a held root](a-vendors-delivery-bound-to-a-held-root.md). Only change signals
stay keyless, by decision.

Inside a scope (a project), an app's agents, a source or destination, a connection, each hold rows and credentials of
their own, and Postgres keeps them from each other as it keeps projects apart. Levee calls each a holder: an opaque key
inside the scope (`agent:{id}`), `WorkScope.Holder`, never part of the scope's key. An operation gets it the two ways it
gets its scope: from its caller (`IHeldPrincipal`, an `IScopedPrincipal` too, held to its own scope's key) or, for the
platform's own work alone, from its input (`IHeldOperation`, `Internal = true`, LEVEE215). The unit of work sets it beside
the scope as its transaction opens (`levee.holder`), and `EnableScopeHolderIsolation(table, column)` (or
`HasScopeHolderIsolation` on a mapping, installed by `EnableDeclaredIsolation`) adds a restrictive policy over the table's
scope's or partition's isolation: a held row is reached only by its holder, compared exactly, a row with none by every
operation in the scope. Closed by default: an operation with no holder, the platform's included, sees no held row. One
reaching every holder's rows declares `[Operation(..., Holders = Holders.Any)]`, shown in the catalog, reported breaking by
`dotnet levee diff` when it changes, and refused to a caller holding one. The Host's start holds every held table to
exactly that policy, over exactly one scope's.

**Why:** a scope's own rows are already held by Postgres; what's inside one needs the same, or each app writes a filter
in its handlers that one forgotten `where` undoes. A holder is the one idea for it: Levee knows nothing of agents, and the
app names its holders. Kept out of the key, it splits nothing the scope owns. One call is in one of three states: no
holder, one holder, or every holder (never one holder and every one at once), so what follows it (a kept read, a key, a
credential's purpose) is never ambiguous.

Its parts:

- **A held caller's place.** It runs only in its own scope's key, as that key's holder, or in no one's scope (holding
  nothing there). Another key, a parent's level, every scope, or an operation reaching every holder is refused
  `scope.holder` before anything opens, whatever the policy grants: one holder key may be used in two tenants. A stream
  ends on its recheck when its caller holds another holder, or the same one in another scope.
- **Writes.** A holder writes its own rows and the scope's unheld ones, so it may clear its own row's holder or take an
  unheld row: neither reaches anything it couldn't read or change already, and what a sibling must never get, a
  credential, is sealed to its holder's purpose. The policy's check is its read's, as the scope's is.
- **The owner and the founding probe** reach every holder's rows: `LeveeOwner.AcrossScopesAsync` sets `levee.holders`,
  and a founding refuses a partition whose only rows are held.
- **Other installers keep it.** Isolating the table's scope again keeps the holder's policy; sharing a held table, making
  it the platform's, read-only to its partition or a parent's, fails its migration.
- **Aggregates.** A held root with parts keeps its holder not null, so its parts' key to it covers the holder, or the start
  refuses it; a nullable holder can't hold a part to its root's holder.
- **Until the holder is carried further,** a held call's read isn't kept (nor any read it's part of), its change signals
  carry no key (a sibling watching the scope hears only that something changed), and a job it enqueues runs holding none.
  A table held by holder isn't yet a root a vendor's delivery is bound to, nor one a long step's credential is handed
  over from: each refuses it at start or as it's read (both built since: [a holder carried wherever the scope goes](a-holder-carried-wherever-the-scope-goes.md),
  [a vendor's delivery bound to a held root](a-vendors-delivery-bound-to-a-held-root.md)).

**What follows, built on this contract** (0.17's `holder-propagation`,
[a holder carried wherever the scope goes](a-holder-carried-wherever-the-scope-goes.md)):

- the holder in a `[Cached]` read's key, after which the read above is kept again;
- in an idempotency key's claim, so a key's answer isn't replayed across holders;
- in the audit record;
- with an enqueued job (`JobPrincipal` an `IHeldPrincipal`, its `Enqueuer`), and a process's confinement and a job's target
  compared by holder as well as scope;
- sealed into a credential's and an OAuth grant's purpose (manage ≠ use: an operation reaching every holder manages a
  credential without opening one), and the grant kind's single-policy proof reading a held table;
- `InboundRootIsolation.ProveAsync(held: true)` for the readers that bind or hand over from a held table.

## Not taken

- **The holder in the scope key** (a subscope per agent, `acme:agent-1`): a subscope is another scope, so the project's
  quotas, kept reads and partition-wide rows would split by agent, and a project-level operation couldn't see its agents'
  rows without becoming every scope's.
- **Unlimited parent depth** (organization → project → agent as parents): every level above the partition costs a mapping
  table, a pin and moves, and an agent isn't above anything; a holder is below the partition, inside it, with none of that.
- **A Chassis-style admission check alone** (`IAdmission` asking whether the caller's agent owns the row): it holds only
  the rows a handler loads through it; a raw query, a listing, a child row or a forgotten check reads a sibling's. Postgres
  holds every statement.
- **The platform seeing every holder by default:** "closed by default" would then hold only for tenants' callers, and who
  reaches across holders wouldn't be in the catalog. A platform operation declares `Holders = Holders.Any` like any other.
- **Holder-aware change signals now:** delivering a held change to its holder alone needs the raise to say whether its
  row is held, a contract of its own; until then a held call's signal carries no key.
