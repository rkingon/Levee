---
bump: minor
---

## Upgrading
- **Outbound webhooks take subscriptions only once every process that writes runs this release:** an earlier writer says
  no event name to the audit, so the operations its writes ran record nothing for any subscription ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Webhooks
- **The package:** a tenant's endpoints subscribed to the catalog's events through `IWebhooks`, each delivery recorded by a
  trigger on the audit in the write's own transaction and sent after it commits by a periodic job through the app's delivery
  operation, `o.Webhooks(w => w.Deliver(due => new <YourDeliverWebhook>(due.Delivery, due.Scope)))`: signed as Standard
  Webhooks by the endpoint's own rotating secret, retried, logged, replayed, a failing endpoint turned off, and a private
  address refused; a tenant's endpoints are its whole scope's, so a holder inside it manages none and its writes record
  nothing ([outbound webhooks, a module of Levee's own](docs/decisions/outbound-webhooks-a-module-of-levees-own.md)).

## Levee
- **`IWebhooks`, `WebhookSender` and the records they answer:** the port an app's handlers call; refused, naming the package,
  where the app doesn't compose Levee.Webhooks.
- **`LeveeErrors.WebhookEventUnknown` (`webhooks.event_unknown`):** a subscription to a name the catalog doesn't publish to a
  tenant.

## Levee.EntityFrameworkCore
- **The audit's writer says, for its transaction alone, the name the write's own event is published under**
  (`levee.audit_event`), never kept on the record.

## Levee.Analyzers
- **LEVEE004 refuses the app's SQL calling webhooks' functions** (`levee_webhook_*`).

## Docs
- **[Outbound webhooks](docs/webhooks.md):** the guide.
