---
bump: minor
---

## Levee.Http
- **One consent sent to a vendor's several hosts:** a provider registered `.AddLeveeGrantOf<TOwner>()` sends the grant
  `TOwner` keeps (`AddLeveeAuthorizationCode`) with `ProviderCredential.Granted(grant)`, to its own origin alone, on its own
  timeouts, logged, traced, billed and told as its own; one consent, one refresh at a time and one disconnect, through
  `AuthorizationCode<TOwner>`, hold for every host. A sharer with a credential of its own, one naming an owner without grants
  or one sharing another's is refused ([One consent, several hosts](docs/connections.md#one-consent-several-hosts),
  [the decision](docs/decisions/one-consent-sent-to-a-vendors-several-hosts.md)).

## Docs
- **The release before's schema is a snapshot of its own:** `tests/Levee.IntegrationTests/Upgrades/0.20.1`, upgraded twice
  to this release's.
