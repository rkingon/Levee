---
bump: minor
---

## Levee
- **A tenant's own sign-in provider is named by its partition and its row (`SchemeName`):** `SchemeName.Of(tenant, id)`
  writes `<partition>.<id>`, and `SchemeName.PartitionOf` and `ProviderOf` read it back, for an operation's `ScopeKey` and
  its handler, in Contracts and Application alike.

## Levee.Identity
- **A tenant configures its own confidential provider:** a supplied scheme named `SchemeName.Of(tenant, id)` is read, its
  trust read and its sealed secret opened, in that tenant's partition alone, so the provider's row is the tenant's, in a
  table isolated by it, written by its owner. A scheme read or trust read the app makes for any other scope is refused
  before its handler runs, and so is any read its handler sends to another partition or across every scope; the secret opens only in a table isolated by scope, from the row whose owner is that partition
  byte for byte; a scheme answered `ProvisionedIn` another partition than its name's isn't offered. A name of no partition
  (a row's Guid) is read as before.

## Docs
- **[A tenant's own provider](docs/sign-in.md#its-client-secret):** the example's `sign_on.configure` refuses, before
  anything's kept, an issuer sign-in can't reach (not https, user info, a query or fragment) and a blank client id or
  entered secret (`sign_on.client_invalid`), since the issuer is the row's for good.
