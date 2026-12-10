---
bump: minor
---

## Levee.Cli
- **A new app's member's job runs as that member:** `dotnet levee new` writes `JobPrincipals`, its `IJobPrincipals`,
  beside the access policy with its tests, and the policy refuses a job nothing restores naming `IJobPrincipals`, not
  itself ([its decision](docs/decisions/a-new-apps-member-job-runs-as-its-member.md)).
