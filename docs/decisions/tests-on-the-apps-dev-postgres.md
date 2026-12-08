---
status: built
release: 0.11.0
from: a consumer
---

# `LeveePostgres` using the app's development image and server settings

Built: `LeveePostgresOptions.Image` is, by default, the image `dotnet levee dev` runs: the app's `<LeveeDevPostgresImage>`,
named once in `Directory.Build.props`, which `Levee.targets` carries into each Test project's run, and `postgres:17-alpine`
where the app names none. A fixture's own `Image` is used over it. Shared servers are pooled by image, each fixture a
database of its own on one: a fixture takes a server whose setup or drop isn't running, and another starts only when
every one of that image is busy with one. An image on Postgres before 16, which Levee's schema doesn't run on, is refused as its
container starts, naming where it was named, rather than failing in the schema on a function it lacks; what the app's
own migrations need of the image (`create extension vector`) fails there, as it does in development.

No server settings are carried: dev sets none (its container runs the image's own, `max_connections` included), so
there are none to mirror. `max_connections` was the consumer's own compose file's, raised because every worktree's tests
shared that one server; dev gives each checkout a server of its own, and a test run starts its own.

**Why:** 0.10 made development's image the app's choice; tests still ran Levee's, so an extension the app's image
carries (pgvector) wasn't there in tests. One property, named once where dev's Hosts and the app's Test projects both
read it.
