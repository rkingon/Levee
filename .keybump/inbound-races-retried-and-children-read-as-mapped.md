---
bump: minor
---

## Levee.Oxbow
- **A delivery whose write lost a race to another delivery is retried** with its attempts, as a failure that may pass is:
  `store.stale` (the aggregate changed since it read it) or `conflict` (a duplicate of a key the other created first). A
  page's deliveries run at once, so a status or a sender's first text was refused for good where a fresh run would have
  read what won. A `conflict` the app declares under its own code, and `store.constraint`, still end it refused
  ([decision](docs/decisions/a-delivery-that-lost-a-race-is-retried.md)).

## Levee.EntityFrameworkCore
- **A child polled per row keyed by bytes (`bytea`) is polled:** the rows its `where` takes are compared by content, where
  every such child was left out and its cursor swept.
- **A child's age kept through an EF converter (Unix seconds in a `bigint`) is read through it:** every poll of the source's
  fan-out threw an `InvalidCastException`.

## Levee.Testing
- **`VendorWire.Reset()`:** drops every answer still queued, an `EveryTime()` included, and what the wire was sent; a test of
  a Host its collection shares calls it first, so an answer a failed test left answers none of the next test's sends
  ([decision](docs/decisions/a-faked-wires-answers-left-for-the-next-test.md)).
- **`InboundPollEnd.Held` says it's a child polled by its age whose step hasn't passed** since its last kept poll, too.

## Docs
- **[A status by its age](docs/inbound.md#a-status-by-its-age):** a page's deliveries run at once, the losing write retried;
  a find-or-create over a unique key; how a test polls a child polled by its age; the status read has a shape of its own
  (`ReadAcmeStatuses`).
- **Held:** [`generate adapter` for a port that both sends and reads, or takes a sealed credential](docs/decisions/generate-adapter-acts-per-method-and-a-sealed-port.md),
  [a `Sealed<TCredential>` for an adapter's test of its own](docs/decisions/a-sealed-credential-in-a-standalone-adapter-test.md),
  [a Projection project in a new app](docs/decisions/a-projection-project-in-the-scaffold.md).
