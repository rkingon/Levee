---
bump: minor
---

## Levee.Testing
- **`LeveeHostPlan.Of<TEntry>(register)`: a pipeline test's drains read over its Host's own settings.** The app's
  Composition registration, run over the settings a `WebApplicationFactory<TEntry>` Host reads in Development (its
  appsettings, user secrets and environment, `ASPNETCORE_`-prefixed variables among them), so a drain the Host's settings
  select is the one the fixture's database grants (`LeveePostgresOptions.Plan`). `dotnet levee new`'s fixture uses it; one
  that built its plan over `Host.CreateApplicationBuilder` missed a setting only a web Host reads.

## Levee.Cli
- **`dotnet levee dev` holds a kept database's drain roles to the Hosts' once the Tool ran.** A database 0.17.2 granted
  another drain's role, with no record of the drains the app declares, was refused before the Tool ran, with a reset as its
  fix, though the Tool's first `LeveeSchema.Drains` run adopts and takes back that role. Dev now runs the Tool first, and
  refuses only a role still reading the audit as a drain once it has, naming `LeveeSchema.Drains` as the fix.
