---
bump: patch
---

## Upgrading
- **A 0.14 migration that isolated a `numeric` column moves its installer:** dropping its type argument (LEVEE189) left a
  migration a new database can't replay, its installer refusing the column before the later migration the Host's start
  names moves it. That call comes out of the earlier migration (and a parent mapping's `EnableScopeParents` with it), and
  the later one makes it after the column moves (a mapping's column and every table that reads it before any installer,
  `EnableScopeParents` once): Levee's policy dropped if it's there (`drop policy if exists`), the
  column to `bigint` where every owner is a whole number in its range, else `text`, then the installer
  ([deploying](docs/deploying.md#from-014-to-015)). The upgraded database is unchanged by the edit.
- **A web's return address that isn't its own is its root, never a 400:** the web's sign-in (`/sign-in`, `o.Paths.SignIn`),
  a guest's start (`/guest`, `o.Paths.Guest`), `LeveeSignIn.SignInAsGuest` and `LeveeSignIn.SignOut` send a `returnUrl` that
  isn't a root-relative path of the web's own to the web's root (`/`, or its mount's, `/app/`), as the provider's pages do; an endpoint's sign-out given one now
  signs out ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).

## Levee
- **The Fix of a Host with no leads, or issuing a kind with none, names the one declaration and who writes it:** the Tool,
  from that declaration, or a migration of its own where the app's migrations write them instead.

## Levee.EntityFrameworkCore
- **The start's Fix for leads that differ from the database's names the Tool's write**, from the declaration the Host
  composes with and never a copy of its own, which put the old leads back on every run and looped the Fix; so does the
  Fix for leads it doesn't list.
- **The start's Fix for a key column of no key's type** drops Levee's policy if it's there and moves the installer's call
  out of the migration that made the column, so a new database replays every migration.

## Levee.Web
- **A `returnUrl` that isn't the web's own goes to its root on every path that takes one:** the sign-in path, a guest's
  start, `SignInAsGuest` and `SignOut`, where most of them answered 400 and the provider's pages went home.

## Levee.Analyzers
- **LEVEE189's Fix says what a call that named a type no key is (`numeric`) does:** the column moves first, in a new
  migration, and the call moves there, after it.

## Levee.Cli
- **`levee new` declares the app's credential leads once,** `<App>Credentials.Leads` in its Contracts: the composition, the
  Tool and the pipeline fixture each read it, where each held a copy, so moving a lead as sign-in.md says no longer leaves
  a Tool rewriting the old ones and a Host that doesn't start.
- **`dotnet levee dev` and `db leads` read the property the composition names in a project it references.**

## Docs
- **Sign-in says where the leads live and how a move is made**, for an app with a Tool and one without; a guest's sign-in
  says where `prompt=login` is sent (the web's challenge) and where it isn't (the provider's return to the authorization).
