---
bump: minor
---

## Levee
- **`IStartCheck` and `StartProblem(wrong, fix)`:** a check of the app's own, or a module's, refusing a Host set up
  wrong as it starts, in Levee's voice (`<what's wrong> Fix: <what to write>`, both required). Composed with its project in
  Application or Adapters, elsewhere registered where the part composes (`services.AddScoped<IStartCheck, YourCheck>()`),
  and run by the start-check runner `AddLeveePostgres` installs, after
  Levee's gating checks, in the same refusal ([Deploying](docs/deploying.md#a-start-check-of-the-apps-own)).
- **`[Brief]` is public:** the app's own shape for a need, on the type it's written with, its `Doc` a file in the app.

## Levee.Cli
- **`dotnet levee brief [HOST] [--no-build]`, run in an app, lists the app's own shapes beside Levee's:** each `[Brief]`
  in the projects and packages its Hosts build with (a module's operations, its Host part), under the same needs,
  marked with its project. It builds each Host first; a Host that doesn't build is named above the index with its fix
  ([Quickstart](docs/quickstart.md#the-brief)). The scaffold's `AGENTS.md` says where an app's entry points.

## Docs
- **[Deploying](docs/deploying.md#a-start-check-of-the-apps-own):** a start check of the app's own.
