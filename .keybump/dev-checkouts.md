---
bump: minor
---

## Upgrading
- **`dotnet levee dev` makes each checkout a database of its own, `levee-<app>-dev-<checkout>`, set up afresh on its first
  run:** the app-wide `levee-<app>-dev` isn't used, copied or removed, since a checkout on an earlier Levee still uses
  it. Dev names it with how to retire it once none does: `docker rm --force --volumes levee-<app>-dev`, then
  `docker volume rm levee-<app>-dev` when its data is that volume (dev says so); a volume of that name left alone carries
  nothing that says it's dev's, so dev never names it (`docker volume inspect` it before removing it).

## Levee.Cli
- **A database per checkout:** `dotnet levee dev`, `dev tool` and `--reset-database` use the checkout's own Postgres, the
  hash of the app root's real path, so two worktrees of one app run side by side, each on its own data; the container
  and its volume carry the app's, the checkout's and the machine's labels, and one of their name without them is refused,
  never used or removed ([decision](docs/decisions/dev-makes-a-database-per-checkout.md)).
- **`<LeveeDevPostgresImage>`:** the image dev's Postgres runs (`pgvector/pgvector:pg17` for an app that needs pgvector),
  as each Host evaluates the property, `postgres:17-alpine` where none names one; data another image wrote is refused,
  with `--reset-database` as the fix ([Postgres](docs/postgres.md#in-development)).
- **`dotnet levee dev down`:** stops the checkout's Postgres, its data kept.
- **`dotnet levee dev prune`:** removes the app's containers and volumes whose checkout is gone (its directory confirmed
  not there, made on this machine), read by their labels, never their names; every checkout still there keeps its own.
