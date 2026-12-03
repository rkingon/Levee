---
status: declined
release: 0.0.1-alpha.6.3
from: a consumer
---

# One configuration shared by an app's Hosts

Not built: a Levee setting or file that every Host of an app reads. Sharing settings between projects is plain .NET:
the same settings in each Host's project directory, one `UserSecretsId` across them, the environment, or a shared file
each Host's `Program` adds itself.

**Why:** it's a legitimate per-app choice with shapes .NET already has, and a Levee one would be another. Where it goes
wrong under `dotnet levee dev` (a file linked only into `bin/`, which `dotnet watch` doesn't read, so one Host is given
dev's database and another keeps its own), dev refuses the run with the fix
([the decision](dev-refuses-hosts-it-would-split-across-databases.md)).
