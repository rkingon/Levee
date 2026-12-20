---
bump: minor
---

## Levee.Cli
- **`dotnet levee new --sign-in`** writes sign-in's wiring on Levee.Identity, the same in every app: the module and the
  Host side referenced, the Host signing people in by an emailed code, the policy's grant to `IdentitySender.Subject` and
  its tests, the pipeline fixture's store, the Tool's store and its webs' clients (`Identity:Webs:<Web>`), and each web
  signing in through the Host with its Development client. The code's delivery and who signs into which web are stubs that
  refuse until the app writes them. It implies `--tool`; the wizard asks it
  ([the decision](docs/decisions/levee-new-with-sign-in.md)).
- **`dotnet levee generate web`** in an app whose Tool registers its webs from `Identity:Webs` (as `new --sign-in` writes
  it) adds the web's Development client there and in the web's own settings.
