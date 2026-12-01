---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# Each app's Tool writing its own bootstrap of the database's roles

Built: `LeveeSchema.Roles(app, jobs)` (`dotnet levee db roles <role> --jobs-role <jobs>`) makes each of the app's login
roles where it isn't, a login with no password, and holds one that is to what Levee's grants and the Host's start
accept: no superuser, `bypassrls`, `createrole`, `createdb` or `replication`. It refuses to name the owner itself, and
revokes what every role gets by default that reaches the app's schema (`create` and `usage` on `public`, `temporary`
on the database). It's the one definition: `dotnet levee dev` and `Levee.Testing` make their roles by it, so
development, an app's tests and production's Tool make them one way, each deploy, before the grants.

Held: each role's password, or the hosting's own way in (an IAM token, a managed identity), is the Tool's to set from
its secrets; Levee never holds one. Revoking PUBLIC's `connect` on the database, or a role's `search_path`, is the app's
own hardening beyond what Levee's grants require, run after it.

**Why:** every app's Tool wrote its own role bootstrap, and one drifted from its own earlier version without anything
noticing. The attributes a role must have are the ones Levee's grants refuse to grant without, so they're Levee's to
make; a role made by the same definition the tests run against can't drift from it. How a role logs in depends on where
the database is hosted, which no definition of Levee's can know.
