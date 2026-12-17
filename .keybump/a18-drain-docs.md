---
bump: patch
---

## Levee.Events
- **The docs name the Tool's 0.18 grant for drains:** the events and Postgres guides said the Tool grants a drain's role
  with `LeveeSchema.DrainGrants(drain)`; they now give `LeveeSchema.Drains(roles)` from the drains the app declares
  (`LeveeOwnerPlan.Of(registered).DrainLogins`), with `DrainGrants` kept for a drain granted by hand. The testing guide
  names `LeveePostgresOptions.Plan`, which grants the drains as the Tool does.
