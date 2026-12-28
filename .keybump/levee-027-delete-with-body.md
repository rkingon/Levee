---
bump: minor
---

## Levee.Http
- **`ProviderRequest.Delete` takes a body:** `Delete<TBody>(path, body)` and `Delete(path, ProviderContent)`, and the same
  two to a tenant's endpoint, as `Put` and `Patch` take one, for a vendor whose API requires a body on a DELETE (a webhook's
  removal naming what it removes). HTTP gives a DELETE's body no general meaning and some proxies drop it, so send one only
  where the vendor documents it ([guide](docs/providers.md#the-typed-client),
  [decision](docs/decisions/a-delete-that-carries-a-body.md)).

## Levee.Analyzers
- **LEVEE023 holds a DELETE's body:** a body given to `ProviderRequest.Delete` is a vendor's record, as one given to `Post`,
  `Put` or `Patch` is.
