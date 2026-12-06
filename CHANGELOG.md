# Changelog

## 0.7.1 (2026-12-05)

Levee's first stable release, on Oxbow 1.0.0. 0.7.0 was tagged but never published: a stable package can't depend on a
prerelease, and Levee depended on Oxbow's release candidate. 0.7.1 is 0.7.0 on Oxbow 1.0.0.

**Upgrading:**

- **Oxbow 1.0.0:** `Levee.Oxbow` and `Levee.Testing` depend on Oxbow 1.0.0, where they depended on 1.0.0-rc.1. An app that
  names Oxbow's packages itself moves them to 1.0.0.

### Repository
- **CI packs as a release does,** at a stable version, so a prerelease dependency fails a pull request (NU5104) rather
  than the release: 0.7.0 was tagged but never published for it.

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
