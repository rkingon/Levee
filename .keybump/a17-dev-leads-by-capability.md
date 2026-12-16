---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` finds API access by the port a composed module provides (`IApiKeys`), as the Host's start does,
  never by the module's name:** it writes the declared credential leads, or refuses them, on that.

## Levee
- **`LeveeComposedModuleAttribute`, the generator's, names the ports each composed module provides**, which the CLI reads
  from the build.
