---
status: held
release: 0.9.0
from: the maintainer
---

# A billed action on a tenant's endpoint

Superseded by [a billed send to a tenant's endpoint names its origin](a-billed-send-names-its-endpoints-origin.md): built in 0.10.0 (`BilledSend.Origin`), and the start refusal below is gone.

Held: a provider registered with `AddLeveeEndpointProvider` refuses `[ProviderAction(..., Billed = true)]` at start, since
a billed send's record names its provider and connection but no endpoint's origin, so two tenants' endpoints under one
provider would reconcile as one vendor. A vendor that bills the platform is a provider of its own, at its fixed address
(`AddLeveeProvider`), and its sends are billed there. What a tenant's endpoint is sent is metered by `provider.attempt`
([a provider's sends, metered](a-providers-sends-metered.md)), best effort and only where a drain takes observed events.
Built in 0.10.0: [the record names the origin](a-billed-send-names-its-endpoints-origin.md), as the attempt's event
does, and the refusal goes.

**Why:** the billed-send record is what an invoice is reconciled against, so it must say where each send went; an endpoint
send recorded without its origin would read as the provider's whole.
