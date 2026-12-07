---
status: built
release: 0.8.0
from: a consumer
---

# `dotnet levee dev` made `app` and `jobs` whatever the Hosts named

Built: dev makes the roles the Hosts name, `Postgres:Logins:app:Username` and `Postgres:Logins:jobs:Username`, wherever
it reads a Host's settings (its appsettings, user secrets, launch profile, the environment), across every Host it would
give its database. The database has one of each: a Host naming none takes it, `app` and `jobs` where none does, and two
Hosts that name different ones refuse the run, as does a name Postgres reads as something else, the owner, or one role
for both. The Tool is given the same keys beside the owner's. A Tool whose sources call `LeveeSchema.Grants` is the one
that grants, and dev's grant steps aside, refusing the run if the Tool left either role ungranted. A kept database
granted to other roles is refused, with `--reset-database` as the fix.

**Why:** a consumer's Hosts and Tool named roles of their own, and dev made `app` and `jobs` and gave
the Hosts those, so its Tool's grants failed on a role that didn't exist, and its Hosts connected as roles its production
didn't have. The names are the app's; dev reads them where the Hosts already keep them. A kept database's grants can't be
moved to new roles without leaving the old ones reaching its tables, so it's started afresh rather than granted twice.
