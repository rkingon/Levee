---
bump: minor
---

## Levee.Cli
- **`dotnet levee connect <Platform> --url URL`:** another Levee platform's operations as a typed provider client in the
  Adapter project, written from the catalog it serves the app's OAuth client there: a method per operation, its records,
  its failure codes, its subscriptions as streams, and the client credentials that call it. Run again it says what the
  platform changed and takes it; `--check` fails CI on a change not taken; `--catalog FILE` connects to a platform whose
  Levee doesn't serve its catalog yet ([Another Levee platform](docs/providers.md#another-levee-platform)).

- **`catalog.json` says which members are `[Secret]` or `[Personal]`** (`"secret": true`), which a connected client's types
  are then marked as. `dotnet levee diff` says a mark added or gone, never as breaking; the next `dotnet levee catalog
  --write` adds them to a committed catalog, which an earlier `levee` tool then can't read: move the tool with the packages.

## Levee
- **LEVEE130 takes a `Guid` send id's text** (`sendId.ToString()`, `$"{sendId}"`) where text is taken, so an operation that
  carries a `Guid` reaches an action keyed by a string without changing its contract.

## Levee.AspNetCore
- **`GET /ops/catalog`:** the operations `GET /ops` lists the caller, as `catalog.json` has them, every type they reach
  included. It moves with `o.Paths.Operations`.

## Levee.Http
- **`[Provider("billing", Platform = true)]`:** a provider that is another Levee platform, on the contract's own wire.
  `ProviderRequest.Watch(operation, input)` opens a subscription, `reply.Answer<T>()` reads a result with the failure the
  platform said, and `reply.Items<T>()` reads a subscription's items. `connect` writes all three.
- **`answer.MapRefusals(e => ...)`:** the other platform's failures in the app's own codes, in its adapter; one it doesn't map
  is `provider.unexpected_response`.
- **A platform's stand-in answers only the operations it writes,** and `Vendor.Refuses(Error.NotFound(code, message))` answers
  as the platform refusing would.
