---
bump: minor
---

## Upgrading
- **Nothing to do unless the app answers flags with its own service:** an app on `Levee.Plans` gates and lists as it did.
  To answer flags with the app's own flag service, register its `IFlagSource` in every process that dispatches, and only
  once every replica runs 0.20 (a 0.19 replica reads `Levee.Plans` alone). While it rolls out, by version or by
  configuration, have it answer null (or what `Levee.Plans` answers) for each flag moving to it, until every process has
  it ([A flag from the app's own flag service](docs/plans.md#a-flag-from-the-apps-own-flag-service)).

## Levee
- **`IFlagSource`: a flag answered by the app's own flag service** (Microsoft.FeatureManagement, OpenFeature, its own):
  asked a `[Flag]`'s name and the partition, it answers on, off, or null to leave the flag to `Levee.Plans` (off without
  it). `[Gated]` admits, refuses `flag.off` and lists by it, and it alone satisfies the start's check of a gate, so an app
  with no plans gates with no `Levee.Plans`; a `[PlanLimit]` still needs `Levee.Plans`. Asked as a check is; one that
  throws fails the call or the listing, never opens the gate
  ([the decision](docs/decisions/a-flag-answered-by-the-apps-own-flag-service.md)).
- **`IFlags.IsOnAsync<TFlag>`:** a handler's read of a flag for its partition, the gate's answer, with or without
  `Levee.Plans`; `IPlans.IsOnAsync` gives the same answer.
- **A gate nothing answers refuses the Host's start** as it starts, not only when the dispatcher is first made.

## Levee.Plans
- **A flag the app's source answers is its answer:** a plan's `Flags` and `SetFlagAsync` hold where it answers null.

## Levee.Analyzers
- **LEVEE240** holds `IFlags.IsOnAsync<T>` to a `[Flag]` record, as it holds `IPlans.IsOnAsync<T>`.
- **LEVEE117** holds an `IFlagSource` as it holds an admission: nothing that acts, nothing that resolves services.

## Docs
- [A flag from the app's own flag service](docs/plans.md#a-flag-from-the-apps-own-flag-service), with a compiled source.
