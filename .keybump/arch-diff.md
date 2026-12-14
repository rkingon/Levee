---
bump: minor
---

## Levee.Cli
- **`dotnet levee diagram diff <BASE.json> <HEAD.json>` and `dotnet levee diagram --diff <ref>`:** what a change does to
  the app's architecture, as markdown for its pull request: operations and subscriptions, tables and their isolation,
  ports, vendors and what each uses in development, references, modules, clients; only what changed, an unknown said as
  unknown with its reason. `--diff` builds the Host at the ref in a temporary git worktree and compares it with the
  working tree ([what a change does to the architecture, shown before its files](docs/decisions/what-a-change-does-to-the-architecture-shown-before-its-files.md)).
- **`diagram` builds and evaluates in the directory it's run from** (`--diff`: each side's Host directory), so the SDK
  that checkout's `global.json` names builds it.
- **A model `diagram diff` reads is refused unless it's a whole v 1 model**, naming what's wrong and how to write it again.

## Docs
- **[In a pull request](docs/shape.md#in-a-pull-request):** `--diff`, and a GitHub Actions job that posts it as a comment.
