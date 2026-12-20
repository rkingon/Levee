---
status: built
release: 0.20.0
from: the maintainer
---

# A flag answered by the app's own flag service

Built ([A flag from the app's own flag service](../plans.md#a-flag-from-the-apps-own-flag-service)): an app that already
runs a flag service (Microsoft.FeatureManagement, OpenFeature, its own) answers Levee's flags through one `IFlagSource`,
`IsOnAsync(flag, partition, ct)`, registered where its composition registers its admissions. What it answers stands
everywhere: `[Gated]` admits, refuses `flag.off` and lists by it, and a handler reads it through `IFlags.IsOnAsync<TFlag>`.
Null leaves the flag to `Levee.Plans` where the app composes it (the platform's setting, else the plan's `Flags`), and off
where it doesn't; a source that throws fails the call or the listing, never falls back. The source alone satisfies the
start's check of a gate, with no `Levee.Plans`; a `[PlanLimit]` still needs `Levee.Plans`. The source is asked as a check
is (LEVEE117 holds what it takes), once per flag in a listing.

**Why:** `[Gated]` was held by `Levee.Plans`' own admission and table, so an app on its own flag service could gate only
through an admission of its own, never stock `[Gated]`, and paid for `Levee.Plans` to keep flags it didn't use. Flags are a
wheel the ecosystem already has; Levee keeps what it adds (a flag named by its type, a gate before the handler and in the
listing, never open by omission) and lets the app say what's on.

**`IFlags` beside `IPlans`:** a handler taking `IPlans` where `Levee.Plans` isn't composed fails the build (LEVEE235), so a
flag read with no `Levee.Plans` needs a port no module provides. `IPlans.IsOnAsync` stays and gives the same answer.

Not taken:
- **The source deciding every flag (a `bool` answer):** a plan's `Flags` and the platform's `SetFlagAsync` would then have
  to be refused wherever a source is registered, so an app couldn't keep "pro turns on exports" in its plans and its
  rollouts in its flag service. Null is the smallest way to let both stand, flag by flag.
- **Adapters for FeatureManagement or OpenFeature in Levee:** each is a few lines of the app's, over the client it already
  configures; a package per vendor is a wheel Levee would keep.
- **A richer evaluation context (the caller, its roles):** a Levee flag is on or off for a partition, which is what a
  gate and a listing can say; targeting a person is the app's flag service's to do inside its handler.
