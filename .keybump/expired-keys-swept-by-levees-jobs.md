---
bump: minor
---

## Levee.EntityFrameworkCore
- **Expired idempotency keys swept by Levee's jobs:** the sweep of processes' keys Oxbow already runs every ten minutes
  removes every key past its lifetime too, in every scope: no new job kind or grant, active once the owner upgrades
  Levee's schema (`UpgradeLeveeSchema`). `LeveeSchema.SweepExpiredKeys()` stays for an app whose processes work no
  queue ([its decision](docs/decisions/expired-keys-swept-by-levees-jobs.md)).
