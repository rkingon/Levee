---
bump: major
---

## Upgrading
- **API keys, registered clients and credential leads are a module of Levee's own, `Levee.ApiAccess`:** an app that issues
  or reads them references it from the Adapter project that declares its context, `<PackageReference Include="Levee.ApiAccess" />`
  (LEVEE210 names the project), and a Host calling `AddLeveeApiKeys()` references `Levee.ApiAccess.Host` too (LEVEE198 holds
  the module composed). Tables, rows, keys under `lvk_` and clients under `lvs_` are kept
  ([API keys, registered clients and credential leads as a module](docs/decisions/api-access-as-a-module.md); [deploying](docs/deploying.md#from-016-to-017)).
- **The owner installs it, every deploy, after a migration calling `migrationBuilder.UpgradeLeveeSchema()` of this release:**
  `LeveeSchema.Modules(LeveeComposition.Modules)`, then the leads (`LeveeSchema.CredentialLeads`), then the grants ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A Host
  composing it doesn't start until it's installed and granted.
- **A Host on Postgres that declares credential leads without composing API access doesn't start.** Without keys or
  clients, take `o.CredentialLeads(...)` out of `AddLeveeOperations` ([deploying](docs/deploying.md#from-016-to-017)).
- **`dotnet levee new` composes no API access unless asked, `--api-access`** (it implies `--tool`; [deploying](docs/deploying.md#from-016-to-017)).

## Levee.ApiAccess
- **New:** API keys (`IApiKeys`), registered clients (`IRegisteredClients`) and the app's credential leads, their tables,
  functions and start checks, composed by one reference from the project that declares the app's context.

## Levee.ApiAccess.Host
- **New:** `LeveeApiKeys` and `AddLeveeApiKeys()`, moved from Levee.AspNetCore, namespace `Levee.AspNetCore` kept.

## Levee.AspNetCore
- **`LeveeApiKeys` moved to `Levee.ApiAccess.Host`.**

## Levee.Identity
- **Key routing and the token endpoint read API access through Levee's core:** where the app doesn't compose it, a
  registered client's copy is no one's and its token isn't live.

## Levee.EntityFrameworkCore
- **Every owner's step takes the credential leads' lock first, then the modules', then its DDL:** `LeveeSchema.Upgrade`,
  `LeveeSchema.Modules`, `LeveeSchema.CredentialLeads` and `LeveeOwner.AdoptClientAsync`, so none waits on another in turn.
- **`LeveeSchema.Modules` is one statement**, holding its locks to its end wherever it runs.
- **`LeveeSchema.CredentialLeads` installs API access where it isn't at this release**, so a migration from before the
  module keeps working; refused where a newer release installed it. On a schema from before 0.17.0 (a 0.16 migration
  rotating the leads, still pending when the packages move, which EF runs before the release's upgrade) it writes the
  leads as 0.16 did, and the deploy's modules step installs API access over them.

## Levee.Testing
- **`LeveePostgresOptions.CredentialLeads`:** the app's leads, written after `Modules` and before the grants.

## Levee.Cli
- **`dotnet levee new --api-access`:** the module composed, its leads declared, the Tool and the pipeline fixture writing
  them after the modules.
- **`dotnet levee dev`** writes the declared leads only where the Hosts compose API access, and refuses leads declared
  without it; `db leads` says an app declaring none composes no API access.

## Levee.Analyzers
- **LEVEE196** takes an activation on `AuthenticationBuilder`, holds a Host side with no endpoint to its activation alone,
  and takes a generic mapping (`MapLeveeWebhook<TSource>`), its Fix naming the type as a placeholder.
