---
status: built
release: 0.8.0
from: a consumer
---

# Expired idempotency keys swept by a schedule every app writes

Built: the sweep of processes' keys Oxbow already runs (`levee_process_keys`, every ten minutes) removes every key past
its lifetime too, across every scope. No new job kind and no new grant: it's the same function, active once the owner
upgrades Levee's schema. `LeveeSchema.SweepExpiredKeys()` stays for an app whose processes work no queue; there's no
`dotnet levee db sweep`.

**Why:** every app ran `SweepExpiredKeys()` on a schedule of its own, and one that didn't kept answers, `[Personal]`
values included, long past their lifetime. Levee already runs a sweep of the same table; a CLI verb wouldn't help, since
the CLI isn't in a deployed image.
