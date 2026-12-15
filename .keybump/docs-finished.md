---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev`'s help names `Levee.Identity.Host`** as the reference that gives a web its `Identity:Authority`.

## Docs
- **[From 0.16 to 0.17](docs/deploying.md#from-016-to-017):** the packages each feature takes, what the build and a
  Host's start refuse, the release's migration, the Tool's order (migrations, modules, leads, grants, sign-in's store),
  the queue's workers rolled first, and an existing inbound root held in a deploy of its own.
- **[A module of Levee's own](docs/modules.md#a-module-of-levees-own) lists every module,** its schema's version, its Host
  side and what a Host calls of it, generated from the packages; a Host side is activated and mapped where it declares
  each, and the Tool may reference one for the module's owner verbs.
- **Sign-in's Host side is named where it's meant:** the Tool's store setup, a Host's health checks, and a web given the
  provider's authority.

## Repository
- **The capability graph (`docs/module-capabilities.md`) is 0.17.0's:** its modules' facts generated from their packages'
  metadata, each module's shipped mechanism apart from the baseline that kept the rest in core, and each gap built,
  decided or linked to where it is.
