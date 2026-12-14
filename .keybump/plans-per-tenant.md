---
bump: minor
---

## Levee.Plans
- **New: what the platform decides for each tenant, as a module of Levee's own:** referenced from the Adapter project that
  declares the app's context, it keeps a partition's plan, its flags and its settings in three tables each partition
  reads and only a platform operation writes, read in the operation's own transaction through `IPlans`
  ([Plans, flags and settings per tenant](docs/plans.md),
  [the decision](docs/decisions/a-tenants-plan-its-flags-its-limits-and-its-settings.md)).
- **`[Gated(typeof(<YourFlag>))]` on an operation:** refused `flag.off` before its handler, and left out of the
  partition's listings, where its flag is off.
- **`[PlanLimit("<your.quota>", <YourLimit>)]` on a plan:** a quota counted by scope holds each partition on it to that
  limit in place of its own.

## Levee
- **`[Plan]`, `[PlanLimit]`, `[Flag]`, `[Gated]`, `[TenantSettings]` and `IPlans`:** what an app declares and reads
  where it composes `Levee.Plans`; without it, a gate or a plan's limit refuses the start, and `IPlans` throws with the
  reference to add.
- **`flag.off`:** a new code, `Forbidden`, for an operation behind a flag that's off for its partition.

## Levee.Analyzers
- **LEVEE240:** a plan, a flag and a tenant's settings are public sealed records declared beside the operations, named
  by their type wherever a gate, a plan or `IPlans` names one.

## Docs
- **[Plans, flags and settings per tenant](docs/plans.md):** a new guide.
