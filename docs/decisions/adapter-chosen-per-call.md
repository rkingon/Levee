---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# An adapter chosen per call, by the caller's mode and the connection configured for it

Held: a router of the app's, in Application, over `IAdapters<TPort>` (`[Port(Many = true)]`, every adapter named): it
reads what decides (the scope's parts, [`Partition` and `Subscope`](scope-read-in-parts.md); the tenant's connections
and the platform's, through ports) and answers `Get(name)` with the app's own value for this call's connection (its id
and its secret, as the app keeps them), which the port's method takes. The adapter turns that into a
[`ProviderCredential`](per-call-credentials.md) at its edge: Application references no `Levee.Http` (LEVEE002). A test
mode that must never reach a vendor is the router answering the simulator's adapter by its name, before anything else
is read. `[Port(SelectedBy)]` stays the shape for an adapter chosen once, by configuration.

**Why:** which adapter serves a call (a tenant's default, then the platform's, by a slug, by a price) is the product's
own decision, made from its own data, with as many rules as it has kinds of customer. Levee already holds what every
such router shares: adapters named and reached only through `IAdapters<TPort>`, never located.
