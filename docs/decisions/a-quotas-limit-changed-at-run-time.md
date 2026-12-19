---
status: held
release: 0.12.2
from: a consumer
---

# A quota's limit changed at run time, per client

Partly superseded by [a tenant's plan, its flags, its limits and its settings](a-tenants-plan-its-flags-its-limits-and-its-settings.md):
since 0.17.0 a limit per plan is Levee.Plans' `[PlanLimit]`, for a quota counted by scope. What remains held is a limit
per client.

Held: a quota's limit is declared on its operation, or on a plan; a limit that differs per client is the app's policy,
decided in its own code, with Levee's quota as the ceiling every call shares. A write can count a client's calls itself
today, a row per client it updates and checks in its own unit of work (a read can't, and a write rolled back counts
nothing), as [A quota](../operations.md#a-quota) tells the two apart. Reopened once a second app needs the
limit itself to vary per client.

**Why:** the one app asking keeps its limits in a policy system of its own, and a resolver hook shaped by one app's
policy would be that app's design in Levee's API.
