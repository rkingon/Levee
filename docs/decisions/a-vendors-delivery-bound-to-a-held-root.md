---
status: built
release: 0.17.0
from: the maintainer
---

# A vendor's delivery bound to a held root: each agent's own connection, its deliveries its own

Built: a source connects from a root whose table is held by holder (`EnableScopeHolderIsolation` over `EnableScopeIsolation`), as
an app's agents each hold their own vendor connection inside a project. A delivery to agent 7's connection is accepted, kept,
deduped, polled, held over a socket and processed as agent 7, and never reaches agent 8's rows or opens agent 8's key.

- **Its caller holds the row's holder.** `ConnectionInScope` is an `IHeldPrincipal`, its `Holder` the row's (blank for none), so
  its writes, kept reads, idempotency keys, audit and jobs are agent 7's as any held caller's are. A job its hook enqueues keeps
  the delivery's binding with the holder in it; `Dispatcher.HoldToBinding` holds every send to exactly that holder, and the inbox's
  `levee_inbound_hold` holds each write's transaction to it, compared as the holder's policy compares.
- **The receipt and the namespace carry it.** The inbox keeps `bound_holder`, and a held connection's namespace names its holder,
  by its SHA-256 in hex, before its owner (`public.agent_lines/{id}@holder:8f629dcb…@scope:acme`), so a delivery's dedupe, a
  poll's cursor and a socket's claim are one holder's with no change to their keys, and a holder of any length fits their
  indexes; the receipt's holder is what's compared. A row given to another agent is another connection, and what it kept under
  its last agent is refused `inbound.binding_changed`; given back to an agent it had before, it's that agent's connection again,
  its pending deliveries processed and its event ids deduped against it, so a different account for that agent is a new row. An
  unheld connection's namespace and job args are what they were, byte for byte; its raw receipt (`to_jsonb`) gains
  `bound_holder: null`.
- **Found reaching every holder, opened holding one (manage ≠ use).** The root is read first in a transaction reaching every
  holder, for where the row is and who holds it (never its keys, account or endpoint); its keys are then read again and opened in
  one holding exactly the row's holder in its scope, under the row's sealed purposes, bound as it was found or no connection.
  An unheld root's table is read in one transaction as before. Opening refuses a transaction reaching every holder outright.
- **Fails closed when a proof is stale.** A transaction reaches every holder only where a proof says the table is held; there it
  proves each table it reads afresh, children included, never from what the Host proved before. A poll's fan-out and a socket's
  supervisor prove their roots as they list, so a Host never sweeps a held connection's cursor or claim it couldn't see.
- **Children:** a held child fits its root only holding exactly its root's holder; an unheld child table is read as before.
- **A held socket** runs as its holder: its long step's handover holds the holder, and rereads the root before it opens anything,
  so a row given back to the project while its holder runs never hands the project's key to agent 7's adapter.
- **Listing and replaying:** `IInboundDeliveries` lists and replays a held delivery to its holder, or an operation reaching every
  holder, alone.
- **A held root on a partition's table is refused at start** (`RootHeldInPartition`): a held caller acts only in its own scope's
  key, so a partition's delivery couldn't write in its subscopes.
- **A `Connect` from settings** returning an `IHeldPrincipal` is refused before anything's kept (`HolderUnbound`): a holder is a
  row's, which only a root names.

## Upgrading

The inbound module's schema is 2: `bound_holder` and its check added, every row kept, every delivery from before bound to no
holder and processed as it was. The accepts gain overloads that bind a holder; the old ones stay, binding none, for a Host from
before through a rolling deploy. Holding an existing root's table by holder is a step of its own: once every Host runs this
release, run the migration, then restart every Host, which proves its roots afresh as it starts. Until a Host restarts, its
webhooks for the newly held rows answer 401 (a transaction holding none can't see them) unless a fan-out, a supervisor's listing
or a held receipt's read has proven the table afresh there since, and its workers read held receipts with fresh proofs. The
module's schema stays 2 through these: a Host checks `bound_holder` is a nullable `text`, the shape 2 installs (reinstalling puts
back one changed by hand), and the namespace's digest is computed by the Host, no object of the database's.

Not taken:
- **The holder in the receipt's unique key, or a column on cursors and claims:** the namespace already splits them per row and
  owner; naming the holder in it splits them per holder with no schema change to any of them.
- **Opening the keys in the read that finds the row:** that read reaches every holder, which manages credentials and opens none.
- **A queued socket hold bound to the namespace its supervisor listed:** a hold is the platform's work for the connection as it is
  when it runs; everything it does, its claim, cursor, caller and key, is the current holder's own.
- **A held root on a partition's table:** a holder is inside one scope's key.
- **An assignment generation on the row, so a row given back to an earlier holder is a new connection:** a holder is the
  binding, as an owner is; an account that isn't the one the holder had is a row of its own.
- **Schema 3 for the holder's digest and the column's shape check:** neither adds an object a Host requires; 0.17.0 ships 2.

**Why:** an app's agents each hold their own vendor account; until now their deliveries could only be bound to the project, so one
agent's vendor events, cursors and keys were every agent's. Carried as every held call's holder is, each agent's are its own.
