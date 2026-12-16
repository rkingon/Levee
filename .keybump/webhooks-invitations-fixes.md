---
bump: patch
---

## Upgrading
- **Webhooks' schema is at version 2:** run `LeveeSchema.Modules(LeveeComposition.Modules)` as the owner (the Tool's
  owner work does every deploy) before the new Hosts start; it adds a column to the deliveries table, keeping every row ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **`WebhookDeliveryState.Unknown` is new:** a `switch` over a delivery's state needs an arm for it ([deploying](docs/deploying.md#from-016-to-017)).
- **A subscription to a write no tenant is ever sent is refused (`webhooks.event_unknown`):** a platform, unscoped,
  parent-level or `Holders = Holders.Any` write's own event. Such a subscription recorded nothing before ([deploying](docs/deploying.md#from-016-to-017)).
- **A webhook delivery operation declaring `Holders = Holders.Any`, or made held to a holder, refuses the start;** it could
  never open its delivery ([deploying](docs/deploying.md#from-016-to-017)).
- **An invitation delivery declared `Idempotency.None` refuses the start,** for `Deliver` and `DeliverToParents`: every
  invitation it would send was refused as it was enqueued ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Webhooks
- **A replay asked for while an attempt is on the wire waits for it:** that attempt is recorded, then the delivery is sent
  again with its whole budget; so is one whose sender was lost, once its lease lapses.
- **The audit's trigger is held as the module makes it:** a replica-only, conditional, deferred or otherwise different
  trigger by the same name refuses the start.
- **A delivery in a state this release doesn't know is listed `Unknown`,** not pending.

## Levee.Invitations
- **A delivery no job may run refuses the start.**

## Levee.Analyzers
- **LEVEE004 names a tenant's webhooks (`levee_webhook_*`) and its fix, `IWebhooks`.**

## Levee.Cli
- **`dotnet levee dev` runs a present Tool however its source installs Levee's modules,** and refuses after it where a
  module is missing or older.
