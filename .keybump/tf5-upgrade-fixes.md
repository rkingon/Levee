---
bump: patch
---

## Upgrading
- **What a module's Host side declares, called where it isn't referenced, names it (LEVEE235):** a Host or Tool left on
  `Levee.Identity` calling `AddLeveeIdentity`, `MapLeveeIdentity` or `LeveeIdentitySetup` is told to reference
  `Levee.Identity.Host`, beside the compiler's CS1061 or CS0103; the same for `AddLeveeApiKeys` (`Levee.ApiAccess.Host`)
  and `MapLeveeWebhook<TSource>` (`Levee.Inbound.Host`). LEVEE210's Fix for such a module says its Host side takes its
  place there ([deploying](docs/deploying.md#from-016-to-017)).
- **A Tool without `LeveeSchema.Modules(LeveeComposition.Modules)` isn't read for the call:** the Host's start and
  `dotnet levee dev` check the database, so it's refused where the modules aren't installed yet and passes where an
  earlier run installed them ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
