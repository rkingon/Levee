---
bump: minor
---

## Levee.Cli
- **`dotnet levee connect <Platform> --url URL`:** another Levee platform's operations as a typed provider client in the
  Adapter project, written from the catalog it serves the app's OAuth client there: a method per operation, its records,
  its failure codes, its subscriptions as streams, and the client credentials that call it. Run again it says what the
  platform changed and takes it; `--check` fails CI on a change not taken; `--catalog FILE` connects to a platform whose
  Levee doesn't serve its catalog yet ([Another Levee platform](docs/providers.md#another-levee-platform)).

## Levee.AspNetCore
- **`GET /ops/catalog`:** the operations `GET /ops` lists the caller, as `catalog.json` has them, every type they reach
  included. It moves with `o.Paths.Operations`.

## Levee.Http
- **`[Provider("billing", Platform = true)]`:** a provider that is another Levee platform, on the contract's own wire.
  `ProviderRequest.Watch(operation, input)` opens a subscription, `reply.Answer<T>()` reads a result with the failure the
  platform said, and `reply.Items<T>()` reads a subscription's items. `connect` writes all three.
