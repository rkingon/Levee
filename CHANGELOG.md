# Changelog

## 0.7.0 (2026-12-05)

Levee leaves the alphas: 0.7.0 is 0.0.1-alpha.6.13's code under the numbering Levee keeps from here, and its changelog
is written a change at a time ([decision](docs/decisions/the-changelog-a-change-at-a-time.md)).

**Upgrading:**

- **No schema of Levee's changes, and none of its code:** 0.7.0 is 0.0.1-alpha.6.13 under the numbering Levee keeps
  from here. Move the packages and the tool manifest's `levee.cli` to 0.7.0.

### Docs
- **[Roadmap](docs/roadmap.md#080):** what was planned for alpha.7 is 0.8.0's, each item in a 0.8.x patch release of its
  own.
- **Decisions:** [the changelog a change at a time](docs/decisions/the-changelog-a-change-at-a-time.md).

### Repository
- **A change's notes in `.keybump/`, by [KeyBump](https://github.com/rkingon/dotnet-keybump):** each change adds its own
  file (`dotnet keybump add`) where it edited `CHANGELOG.md`, so no two branches conflict there; a release merges them
  (`dotnet keybump release <version>`). CI fails a pull request that changes `src/`, `docs/` or what's packed without
  one. A decision's `release: next` is stamped with the version as it's released. Releases past the newest two move
  to `docs/changelog/<version>.md`.
- **A push without one is refused** by `.githooks/pre-push`, once a clone runs `git config core.hooksPath .githooks`.
- **Publish refuses a tag** that isn't `CHANGELOG.md`'s newest release, on the commit that released it.

## 0.0.1-alpha.6.13 (2026-12-05)

A fixture's database on a server the run shares, rather than a container of its own
([decisions](docs/decisions/a-database-per-fixture-on-a-shared-server.md), [guide](docs/testing.md#several-fixtures-one-server)).

**Upgrading:**

- **No schema of Levee's changes, and no fixture's behaviour:** a start without `Shared` has a container of its own, as
  before.

### Levee.Testing
- **`LeveePostgresOptions.Shared`:** a start gets a database of its own (`levee_<n>`, never reused in a process; its
  `Settings` name it) on a container the run's shared starts of the same image share, set up as every start is, and
  dropped when it's disposed. A container takes one setup or drop at a time, and a start that finds none free starts
  another; containers stay up for the run, and one whose setup failed takes no more starts. Roles are the server's,
  and the database is made from `template1`: a fixture that needs its roles or its image's own database to itself
  leaves it off. With `Database` named, refused before any container starts (`SharedNamedDatabase`).
