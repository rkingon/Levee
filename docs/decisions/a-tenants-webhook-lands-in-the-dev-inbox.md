---
status: built
release: 0.17.0
from: a trial
---

# A webhook sent to a tenant's endpoint lands in the dev inbox

Built: Levee.Webhooks' provider for tenants' endpoints (`levee_webhooks`) declares its one action a delivery
(`[Delivers(DeliveryChannel.Webhook)]`) and registers its capture, so under `dotnet levee dev` each delivery is captured
at the transport's edge, never sent, and kept in the inbox (`dotnet levee dev inbox --channel webhook`): to the endpoint's
origin alone (its path and query, sealed on its row, never), the event's name its subject and its data its text. Its job
runs as against a tenant: the attempt answered 2xx, the delivery recorded sent. One event's id is every subscribed
endpoint's `webhook-id`, so a capture keyed by a vendor key is also keyed by the endpoint's row: each endpoint's delivery is
one in the inbox, a repeat of it the same one.

**Why:** a trial's delivery traced `provider levee_webhooks.deliver captured 200` and its row was sent, and the inbox said
"No delivery captured yet": the provider dropped every send in Development (`Dev = DevUses.Drop`), which answers without
offering anything to the collector, while [the inbox](../dev.md#inbox) promises a webhook to a tenant's endpoint lands
there. A declared delivery is the inbox's one shape ([a provider's delivery](a-providers-delivery-lands-in-the-dev-inbox.md)).

**Not taken:** a drop that also offers to the inbox (a second way in, for one provider, beside `[Delivers]`).
