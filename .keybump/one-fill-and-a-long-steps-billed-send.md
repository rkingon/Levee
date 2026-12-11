---
bump: minor
---

## Levee
- **One fill per kept read:** concurrent misses of a `[Cached]` read under one key wait on one run of its handler in a
  process, holding no transaction or connection while they wait, and are answered what it kept as a hit is, each told
  the billed sends it saved; a fill that keeps nothing leaves each to run the read itself, checked again and counted once.
  Across replicas each process may still fill once ([guide](docs/caching.md#when-many-ask-at-once),
  [held](docs/decisions/one-fill-across-replicas.md)).
- **A kept read is kept by nothing it depends on beyond its partition:** a read sent two sends below it, or by its
  admission, that reads another partition keeps nothing above it, as one sent by its handler already didn't.

## Levee.Http
- **A billed send from a long step:** a process's long step's adapter sends a billed action, recorded under the process
  and its caller in the scope its run is held to, in a transaction that first takes the run's hold, and metered as the
  process; it ends with the step. A billed send outside both an operation's handler and a long step is still refused
  ([guide](docs/jobs.md#a-billed-send-from-a-long-step)).

## Levee.Testing
- **`BilledSendRecorder`** records a long step's send under its process and caller.
