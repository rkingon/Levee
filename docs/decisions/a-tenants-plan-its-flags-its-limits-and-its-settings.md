---
status: built
release: 0.17.0
from: the maintainer
supersedes: a-quotas-limit-changed-at-run-time
---

# A tenant's plan, its flags, its limits and its settings, decided by the platform

Built ([Plans, flags and settings per tenant](../plans.md)): `Levee.Plans`, a module of Levee's own, keeps what the
platform decides for each tenant, in three tables each partition reads its own rows of, in every subscope, and only a
platform operation writes (`EnableScopePartitionReadOnly`'s policy, which the Host's start holds them to):

- **A plan** is a `[Plan("pro")]` record, one the `Default`; a platform write puts a partition on another with
  `IPlans.SetPlanAsync`, and the partition's operations read it with `PlanAsync`.
- **A flag** is a `[Flag("exports.csv")]` record, on where the partition's plan turns it on, unless the platform set it
  otherwise there (`SetFlagAsync`, null giving it back to the plan). An operation behind one is `[Gated(typeof(...))]`:
  the module's `IAdmission` refuses it `flag.off` where it's off and leaves it out of that partition's listings; a handler
  that only varies asks `IsOnAsync<TFlag>`.
- **A quota's limit per plan** is `[PlanLimit("lookups", 10_000)]` on the plan, for a quota counted by scope: in place of
  the declared `Limit`, up or down. Core asks a module for the limit (`IQuotaLimits`, internal), in the call's own
  transaction, and counts as it always has, where it always has; the plan supplies the limit, never the count (G22).
- **A tenant's settings** are a `[TenantSettings("retention")]` record, every member defaulted: what a partition the
  platform set nothing for reads (`SettingsAsync`), set by a platform write (`SetSettingsAsync`).

Each is a public sealed record beside the operations it's for, named by its type wherever it's used (LEVEE240); an
operator's input names a plan or a flag as text, and one no record declares is `input.invalid`. A gate or a plan's limit
in a Host that doesn't compose `Levee.Plans` refuses the start, and `IPlans` there throws with the reference to add, so
nothing is open by omission. A partition kept on a plan no longer declared fails what reads its plan (its plan and flags,
a gate, a quota by scope, a listing holding a gated operation), naming it, rather than have its limits guessed; its settings are its own and still read.

A quota's limit per client stays the app's policy, as [a quota's limit changed at run time](a-quotas-limit-changed-at-run-time.md)
held it: no second app has asked for one, where every app with paying tenants has plans.

Not taken:
- **Plans, flags and their limits configured in code at the composition (`o.Plans(...)`), or kept in the database:** the
  build could see neither, so a gate naming a flag no plan turns on, or a limit for a quota no operation declares, would
  compile; and one kept in the database changes what a tenant is allowed with no diff anyone reviews.
- **A flag read by its name (`IsOn("exports.csv")`):** a typo compiles and is off forever; the type is what the build
  follows.
- **A gate in the dispatcher:** an admission is what decides before a handler, in its transaction, and a module adds one
  (C4); the dispatcher gains only the limit's seam, which the quota's count needs where it's taken.
- **A tenant's own preferences as tenant settings the tenant writes:** what a tenant decides for itself is its own
  aggregate under its partition's isolation, which Levee already holds; a second shape for it would hold nothing more.
- **Plans' tables under partition isolation, written by the tenant's operations:** a tenant's write could then raise its
  own plan, whatever the handler meant.

Not yet:
- **A plan's own settings values** (`pro` giving `Seats = 50`): settings are the platform's per tenant, defaulted by their
  record.
- **A per-plan limit for a quota counted by subject, member or parent**, and **an organization's plan** its partitions
  inherit.
- **Flags, plans and tenant settings in `catalog.json`**, held by `dotnet levee diff`; a flag read from a web.
- **A plan set ahead of a tenant's founding:** a founding takes a partition none of the platform's rows name, so the plan
  is set after.
- **Rollouts by percentage or per user, a plan's history or scheduled change, billing**, and owner verbs (`db plans`).

**Why:** every product with paying tenants ends up writing the same three things (a plan column, feature checks, and
per-plan limits), and each compiles wrong the same ways: a plan column a tenant's own write can change, a feature
checked by a string, a limit read in a handler and enforced beside the count instead of with it. A module holds the
shape once, on the seams a module of Levee's own already has: its tables under Levee's isolation, an admission, and the
limit of a quota core still counts.
