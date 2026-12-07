---
bump: minor
---

## Upgrading
- **Run `UpgradeLeveeSchema`:** a billed send's writers stop counting in a read's generation, so a tenant's `[Cached]` read that bills a vendor is answered again and drops none of the tenant's other kept reads. Until the owner upgrades, each send still drops the tenant's kept reads, as before; the writers an earlier release calls keep working through a rolling deploy.
- **What's kept for a `[Cached]` read is a result and the billed sends its fill made:** every key carries the format, so what an earlier release kept is never answered and the first call after a deploy runs its handler.

## Levee
- **`[Cached(Shared = true, AcrossScopes = true)]`:** on an `Unscoped` read of what no tenant owns (a market rate, a public search), one result for every caller in every scope, kept its seconds whatever commits. A tenant's credential sent under it (an `Authorization` or `Cookie` header set by hand included) is refused before anything leaves, a stream is neither opened nor read under it, and a kept read it sends is neither answered from the cache nor kept ([guide](docs/caching.md#kept-for-every-tenant), [decision](docs/decisions/a-paid-public-read-kept-for-everyone.md)).
- **`ProductEvent.Provider` (`ProductEventProvider`), kind `provider.attempt`:** each attempt of a provider's send as an observed product event, under the call whose handler made it; and each billed send a kept read saved a call, `outcome: saved`, `saved_from` its id ([guide](docs/events.md#a-vendors-sends), [decision](docs/decisions/a-providers-sends-metered.md)).

## Levee.EntityFrameworkCore
- **A billed send counts in no read's generation:** `levee_billed_send_begin` and `levee_billed_send_end` no longer move the partition's generation; a read of `IBilledSends` keeps nothing, nor does any read it's part of; a partition with one is still taken to a founding, which reads the sends themselves.

## Levee.Http
- **Every attempt metered:** a provider's, a tenant's endpoint's and a client-credentials token endpoint's, through the app's drains where it registers one: its provider, action, connection, an endpoint's origin, attempt, outcome, duration and call id. Nothing is written per send, and nothing is built without a drain.

## Levee.Analyzers
- **LEVEE121 refuses `AcrossScopes`** on any read that isn't `Unscoped` and `Shared`, as the catalog does.
