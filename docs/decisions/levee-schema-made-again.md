---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# The app's first migration after `dotnet levee dev` failed: function levee_scope already exists

Built: `LeveeSchema.Create` (`AddLeveeSchema`, `db schema`) and `LeveeJobsSchema.Create` (`db schema --jobs`) are safe to
run where their objects are already there. Levee's functions are made with `create or replace`, its tables and indexes
`if not exists`, its trigger dropped and made again, then `Upgrade` as before; each of Oxbow's migrations runs only past
the version Oxbow records. Run twice they leave the catalog running once left (objects, columns, policies, privileges),
no table is dropped or rewritten, and over an installation from an earlier release `Create` does what `Upgrade` does.
dev and Levee.Testing run the same definitions every time, and dev's refusal of a pending migration that makes the
schema again (`--reset-database`) is gone.

**Why:** a fresh scaffold has no migration, so its first `dev` makes Levee's schema; the app's first migration, written
as the docs say, then made it again and failed. Making `Create` safe to run again keeps the one documented first
migration right for production (an empty database) and for development (one dev made) alike, in either order. The
alternative, dev leaving Levee's schema to a migration it hasn't seen yet, can't know what migration is coming, so it
would have made `dev` before the first migration need a migration, or a reset once one arrived. `Create` over an older
installation upgrades rather than refusing: `Create` has always been the base objects then `Upgrade`, and every step of
`Upgrade` is already safe to run again, so the end state is a fresh one's, which the alpha.5 installation's test holds.

Held: Oxbow's own migrations (`OxbowSchema.GetMigrations(0)`) in an app's migration are Oxbow's SQL, not safe to run
again over tables dev installed; `LeveeJobsSchema.Create()` is what a migration runs.
