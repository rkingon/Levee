---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A fresh scaffold under `dotnet levee dev` died on its empty connection strings

Partly superseded by [`dotnet levee dev`: a database per checkout](dev-makes-a-database-per-checkout.md): since 0.10.0
the database is each checkout's, not the app's; what remains is that dev sets it up as production's owner does, gives
each Host its roles and never the owner, and guesses no table's scope.

Built: `dotnet levee dev` provisions a development database for each Host it runs in Development with no
`ConnectionStrings:Postgres` of its own. A Postgres in Docker named for the app (`levee-<app>-dev`), its data in a volume
of that name, on `127.0.0.1` at a port remembered beside dev's others; set up every run as production's owner sets one
up, by the steps Levee.Testing runs (one definition, `OwnerSetup`, each step safe to run again): the app's role and the
jobs role, Levee's schema and Oxbow's tables (unless the app's migrations make them), the app's migrations by its Tool or
else `dotnet ef`, the job table and the grants. Each Host is given the two roles' connection strings, never the owner's.
A Host with its own keeps it; `--no-database` opts out; `--reset-database` starts it empty. A Host started anywhere with
no connection string refuses to start naming the setting, `dotnet levee dev` and the `db` commands.

Held: isolating a table for the app. Which rows are a tenant's is the app's to declare, in the migration that creates the
table; dev lists each table no policy holds with the commands that print one, and never guesses a scope column.

**Why:** reaching a first page meant the quickstart's owner SQL, two logins, the schema, migrations and grants by hand,
and getting any of them wrong failed at start with Npgsql's `ArgumentNullException (Host)`, which names neither the
setting nor the fix. Running Levee.Testing's steps keeps development, the pipeline test and production's owner on one
setup, so dev can't drift into a database production wouldn't have (an owner connection, a role that bypasses row-level
security). The container is named for the app, so an app's checkouts share one; `--reset-database` is the way out when
their migrations diverge.
