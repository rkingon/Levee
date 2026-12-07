---
status: built
release: 0.10.0
from: a consumer
supersedes: dev-provisions-a-database
---

# `dotnet levee dev`: a configurable image, a database per checkout, `down` and `prune`

Built: each checkout gets a Postgres of its own, `levee-<app>-dev-<checkout>`, the hash of the app root's real path:
the one identity `dev`, `dev tool`, `--reset-database`, `dev down` and `dev prune` share, so two worktrees of one app run
side by side, each on its own data, the second's port moving past one the first took. Its image is the app's, the MSBuild
property `LeveeDevPostgresImage` as each Host evaluates it (`pgvector/pgvector:pg17`, once, in `Directory.Build.props`),
`postgres:17-alpine` where none is named; the volume records the image that wrote it, and data another image wrote is
refused, with `--reset-database` as the fix. The container and the volume carry labels (dev's, the app's, the checkout's
path, the machine's), and one of their name without this checkout's is refused, never used or removed. `dev down` stops
the checkout's, its data kept. `dev prune` removes the app's containers and volumes whose checkout is gone (its directory
confirmed not there, made on this machine), each read by its labels, never by its name, and keeps every checkout's that
is still there, stopped or not. `dev tool` runs against the checkout's database, as before: its boundary is unchanged.

Not done: the app-wide `levee-<app>-dev` from before isn't used, copied or removed, since a checkout on an earlier Levee
still uses it; dev names it, with the `docker` commands that retire it once none does. A new checkout starts empty and
is set up as before, its Tool seeding what it seeds. `Levee.Testing` doesn't read `LeveeDevPostgresImage`: a fixture
names its image in `LeveePostgresOptions.Image`.

**Why:** a consumer asked for a container per checkout, `down` and `prune`, and an image it chooses: it needs pgvector,
which `postgres:17-alpine` doesn't have. One database for every checkout put each checkout's migrations over the others'. The maintainer reversed "an app's checkouts share
one": a checkout is the unit a developer works in, and `--reset-database` was the only way out when their migrations
diverged. The image is the app's because the extension is, so it's committed with the app, not set per developer. What
dev removes it proves is its own (labels, not a name's prefix), since a volume is a developer's data.
