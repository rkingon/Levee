---
bump: minor
---

## Levee.Cli
- **`dotnet levee diagram [HOST] [--json | --mermaid | --c4] [--view modules|roles|operations|data]`:** a Host's
  architecture read from its build, as `catalog` reads it: its projects by role and their references, its modules, the
  operations and subscriptions it serves, its ports, adapters and vendors (each with what it uses in development), the tables its migrations make and the
  isolation each installs (read from each migration's `Up` as compiled), and the clients and Tool its solution lists
  beside it. `--json` is the model (v 1), in a fixed order; what the build doesn't prove is unknown, saying why
  ([a diagram of the app, read from its build](docs/decisions/a-diagram-of-the-app-read-from-its-build.md)).
- **`catalog`'s read of a build directory takes its assemblies in name order**, so which of two copies wins is the same
  on every machine.

## Docs
- **[The examples' architecture](docs/reference/architecture.md):** the docs' examples, drawn by `dotnet levee diagram`
  from their build. [The shape of an app](docs/shape.md#seen-whole) says how to draw your own.
