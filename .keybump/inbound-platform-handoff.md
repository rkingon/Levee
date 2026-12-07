---
bump: minor
---

## Upgrading
- **A platform's delivery accepted before 0.10.0 is handed nowhere:** it's taken to have written at the platform's level,
  so a hook calling `HandToAsync` ends it refused `inbound.handed_elsewhere`, and a replay does too. Let pending ones
  settle before deploying a hook that hands work to a partition.

## Levee
- **`InboundSender.HandToAsync(partition)`:** a delivery bound to the platform (one short code, or one polled inbox, every
  project shares) hands itself to the one partition the app's routing chose, and everything it sends from there runs in
  that partition's own key or one of its subscopes, as the system. Recorded once, so a retry or a replay hands it to the
  same partition; another, or one after a write at the platform's level, ends the delivery refused
  `inbound.handed_elsewhere`. Once handed, a job isn't enqueued and a process isn't started from it. A platform's delivery
  accepted before 0.10.0 is taken to have written at the platform's level, and is handed nowhere. See
  [Handed to one partition](docs/inbound.md#handed-to-one-partition).
- **A `[Cached(Shared = true)]` read keys a vendor's delivery by its binding too:** what another caller's read reached
  isn't answered to a delivery its binding would refuse it.

## Levee.EntityFrameworkCore
- **The inbox holds a platform's delivery to the platform's level or the one partition it was handed to, never both:**
  `levee_inbound_hold` refuses a write anywhere else, and `levee_inbound_hand` records the partition by the running
  attempt alone.

## Levee.Oxbow
- **`IJobs.StartAsync`, `IJobs.EnqueueAsync` and `IPlatformJobs.EnqueueAsAsync` from a delivery handed to a partition**
  are refused: each would run later where nothing holds it to the partition.
