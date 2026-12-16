---
bump: patch
---

## Levee.Cli
- **Each Host `dotnet levee dev` runs holds a credential of its own:** `LEVEE_DEV_TOKEN` is now that Host's, made from the
  run's token for its launch and project, never the run's token itself. The collector takes it only for what a Host
  sends (its records, and a sign-in's take from a Host that signs people in). Every proof before a replay or a playground
  call is made with it, so what a Host is handed no longer reads another Host's records, drives the CLI's routes, or
  answers as another Host (the run's token stays in the checkout's `.levee`, readable by the developer's user, which a
  Host's code runs as). A second `dotnet levee dev` of the checkout joins only a collector of the same tool: stop a
  0.17.0 `dotnet levee dev` of the checkout before starting one of this release, since neither joins the other's. Nothing
  changes on the Host's side ([the collector](docs/dev.md#the-collector)).
