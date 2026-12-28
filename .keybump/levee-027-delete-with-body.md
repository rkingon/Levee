---
bump: major
---

## Upgrading
- **A DELETE declared `Acts.Reads` no longer builds (LEVEE023):** declare it `Acts.Idempotently` where a repeat lands the same
  state (a delete by id), otherwise `Acts.ByKey` or `Acts.Once`, and send it from an operation declaring `Effects.External`.

## Levee.Http
- **`ProviderRequest.Delete` takes a body:** `Delete<TBody>(path, body)` and `Delete(path, ProviderContent)`, and the same
  two to a tenant's endpoint, as `Put` and `Patch` take one, for a vendor whose API requires a body on a DELETE (a webhook's
  removal naming what it removes). HTTP gives a DELETE's body no general meaning and some proxies drop it, so send one only
  where the vendor documents it ([guide](docs/providers.md#the-typed-client),
  [decision](docs/decisions/a-delete-that-carries-a-body.md)).

## Levee.Analyzers
- **LEVEE023 holds a DELETE's body:** a body given to `ProviderRequest.Delete` is a vendor's record, as one given to `Post`,
  `Put` or `Patch` is.
- **LEVEE023 refuses a DELETE declared `Acts.Reads`:** `ProviderRequest.Delete` made in an action that says it changes nothing
  at the vendor no longer builds (see Upgrading).
