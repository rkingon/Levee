---
status: built
release: 0.17.0
from: the maintainer
---

# Outbound webhooks, a module of Levee's own: a tenant's endpoints sent its committed events

Built ([Outbound webhooks](../webhooks.md)): `Levee.Webhooks`, composed by one reference from the Adapter project that
declares the app's context and installed by the Tool's `LeveeSchema.Modules(LeveeComposition.Modules)`. A tenant subscribes
its endpoints through the app's own operations calling `IWebhooks`, to names the catalog publishes to it (a write
operation's event, or a declared `[ProductEvent]`); anything else is `webhooks.event_unknown`.

- **Recorded with the write (G25):** a trigger on the audit records, as each write's record lands in its transaction, one
  delivery per endpoint of the record's exact scope subscribed to an event it carries, its body fixed then from what the
  audit keeps (redacted as the audit is), its `webhook-id` the product event's id. A write that rolls back records nothing;
  a subscription changed later changes nothing already owed. The operation's own event is matched by the name this release
  publishes it under, which the audit's writer sets for its transaction (`levee.audit_event`), never kept on the record: a
  renamed, ignored or internal operation records nothing for a subscription to its old name.
- **Sent after the commit:** a periodic job claims what's due under a lease and claim of its own, and sends each through the
  app's delivery operation (internal, in the delivery's scope, `Effects.External`), dispatched as `WebhookSender` within that
  scope, whose handler calls `IWebhooks.SendAsync`; the send is Levee.Http's provider for tenants' endpoints, so a private
  address is refused as it connects and each attempt is an observed event. The attempt is recorded by the job from what the
  endpoint answered, whatever the handler returned.
- **Retried, logged, replayed, turned off:** every attempt is logged with its outcome; a failed one is retried with doubling
  waits up to `Attempts`; a tenant's write replays a delivery as recorded, under the same `webhook-id`; `TurnOffAfter`
  endpoint failures in a row turn the endpoint off, visible on its list, still recording, until the tenant turns it on.
- **Signed by the endpoint's own secret:** Standard Webhooks, through `ProviderCredential.Signed`, the twin of
  `InboundSignatures.StandardWebhooks`; a Levee-issued `whsec_` secret answered once, `[property: Secret]`, rotated with the
  one before signing beside it for `Overlap`. The endpoint's path and each secret are sealed under the endpoint's row and
  origin, as an entity's are, and opened only by the delivery operation that loaded them.
- **A holder inside the scope (0.17's holder):** a tenant's endpoints are its whole scope's. A caller held to a holder, or an
  operation reaching every holder's rows, manages none of them, refused in the port and in the module's functions; and a
  write of theirs records nothing, since what it carries may be what the scope's own callers can't read.
- **Held:** the module's tables are reached through its functions alone, each held to its caller (the scope's own, or the
  job's sender at the platform's), checked at start with the audit's trigger; the app's SQL calling them fails the build
  (LEVEE004).

Not taken:
- **Deliveries read later from a drain:** by then subscriptions may have changed, and what was owed at the write is lost.
- **A job enqueued with each write:** the app's role enqueues Levee's kinds alone, the trigger that sees the audit can't name
  Oxbow's table and queue, and a hook after the audit in core's unit of work would be a seam for one feature. A periodic job
  sends what the write recorded; its period (`Every`) bounds the wait.
- **An operation of Levee's own to send:** a package declares no operations (G24); the app's delivery operation, granted to
  `WebhookSender` by its policy, is invitations' shape.
- **`ParentWriteJobs` (G21):** nothing is enqueued from a write, and a write at a parent's level is no tenant's.
- **A refusal at start for a module composed with no delivery:** it subscribes nothing, so it records nothing; subscribing
  without one is refused as it's asked. Where what the app registers takes `IWebhooks`, superseded:
  [it refuses the start](webhooks-taken-with-no-delivery-refuse-the-start.md).

Not yet:
- **A holder's own endpoints,** sent its own writes' events: the audit keeps each write's holder (0.17's
  holder-propagation), so an endpoint could be held as its rows are, and sent only its holder's records.
- **Events of a parent's level, the platform's, or no one's scope.**
- **An endpoint pointed elsewhere:** unsubscribe and subscribe again, with a new secret.
- **Personal members unredacted:** the payload is what the audit keeps.
- **A wake on commit** (a notification) in place of the period, and **a replay of a range**.
- **A build rule for `IWebhooks` without the module:** refused at run time, naming the package.

**Why:** every platform ends up sending its tenants' systems its events, and writes the same outbox, HMAC, retry and
off-switch by hand; recording the obligation in the write's own transaction is the one way none is lost, invented, or sent
for a rollback.
