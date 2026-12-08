---
status: open
release: next
from: a trial
---

# A member's first job in a new app refused `access.unconfigured`, its message naming the access policy

Open, slotted into [0.12.0](../roadmap.md#0120): `dotnet levee new` writes the `IJobPrincipals` that turns the subject
a job stores back into the scaffold's own member, with a test beside the access policy's, and a refusal of a
`JobPrincipal` nothing grants names `IJobPrincipals`, not the access policy.

**Why:** jobs are on in every new app, and a job runs as a `JobPrincipal`, which the scaffold's policy grants nothing,
so the first member operation a member's write runs as a job or a process's step is refused on every attempt. The
message says to grant it in the access policy, where it doesn't belong; [the guide](../jobs.md#an-operation-as-a-job)
says `IJobPrincipals`, but its example restores a principal the scaffold doesn't have.
