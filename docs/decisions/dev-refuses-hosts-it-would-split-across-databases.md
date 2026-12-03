---
status: built
release: 0.0.1-alpha.6.3
from: a consumer
---

# Two Hosts under `dotnet levee dev` ran on different databases, and nothing said so

Built: `dev` refuses a run that would give some Hosts the database it provisions while others name a `Postgres:Host` of
their own, as each one's environment reads it (`appsettings.json` and `appsettings.{environment}.json` in its project
directory, its user secrets in Development, its launch profile, the environment). The fix: give them the same settings
in the project directory, where `dotnet watch` reads them (a file linked only into `bin/` isn't read), or run
`dotnet levee dev --no-database`. A migration, by the Tool or `dotnet ef`, that fails on `role "X" does not exist` is
told that dev makes the roles `app` and `jobs` alone.

**Why:** a Worker whose appsettings were linked only into `bin/` read none of them under `dotnet watch`, so dev gave it
its own database, while the Server named the app's. Each started; they shared nothing. The refusal claims no more than
what dev read: it doesn't know which database is right, only that the Hosts it runs would be on two.
