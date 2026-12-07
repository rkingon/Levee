---
status: built
release: 0.10.0
from: the maintainer
supersedes: billed-actions-on-a-tenants-endpoint
---

# A billed send to a tenant's endpoint names its origin

Built: `AddLeveeEndpointProvider` takes `[ProviderAction(..., Billed = true)]`, and a billed send's record names the
origin of the tenant's endpoint it went to (`BilledSend.Origin`, the endpoint's canonical scheme, host and port), as
`provider.attempt` does, so a tenant's endpoint the platform pays for is reconciled as a vendor is. A send to a
provider's own address names none, and so does every send recorded before. The record keeps the origin alone, never the
path or query, which can carry the tenant's secret. A Host with a billed action starts once its installation is
upgraded to this release's writers; an instance of 0.9.x still running through the upgrade records by its own, naming
no origin. A kept read's hit tells the send it saved by id (`saved_from`), whose record names the origin; the event
itself doesn't repeat it.

**Why:** the record is what an invoice is reconciled against, so it says where each send went; held in 0.9.0 until it
could, since two tenants' endpoints under one provider would have read as one vendor.
