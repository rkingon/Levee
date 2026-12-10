---
status: built
release: 0.12.0
from: a trial
---

# A member's first job in a new app refused `access.unconfigured`, its message naming the access policy

Built: `dotnet levee new` writes `JobPrincipals`, the `IJobPrincipals` its member needs (`job.Member ? new
Member(job.Subject) : job`), beside the access policy, registered where the app composes, with `JobPrincipalsTests`
beside `AccessPolicyTests`. A member's job or process step runs as that member, held to their membership as it is when it
runs. A job reaching the scaffold's policy as itself (the platform's, or someone `JobPrincipals` doesn't restore) is
refused `access.unconfigured` naming `IJobPrincipals` and `JobPrincipals`, and Levee's own refusal of a member's job
restored as anything else (`JobChecks.MemberUnrestored`) names it already. A pipeline test of the scaffold, with and
without a Composition project, grants a membership as the owner and runs a member's job to completion.

**Why:** jobs are on in every new app, and a job runs as a `JobPrincipal`, which the scaffold's policy granted nothing, so
the first member operation a member's write ran as a job or a process's step was refused on every attempt, its message
sending the developer to the access policy, where it doesn't belong. The scaffold's member now being a person
([its caller](a-new-apps-caller-is-a-member.md)), its job restored as anything else would be cancelled.
