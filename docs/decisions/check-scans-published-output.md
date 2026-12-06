---
status: declined
release: 0.8.0
from: a consumer
---

# `dotnet levee check` scanning a publish's output for secrets

Declined: `check` reads the app's sources, not what a publish produced.
[LEVEE037](../rules.md#levee037-a-secret-setting-is-never-committed) already refuses a `[Secret]` setting in any
appsettings file, which is what a publish copies of the app's settings.

**Why:** what else an image holds is what its own Dockerfile copies, which no rule of Levee's sees; scanning a
directory of binaries would promise more than it could hold.
