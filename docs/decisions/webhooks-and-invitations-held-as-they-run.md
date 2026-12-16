---
status: built
release: 0.17.0
from: an audit
---

# Webhooks and invitations held as they run, not as they look at start

Built: a replay asked for while an attempt is on the wire waits for it (webhooks' schema 2: a pending replay on the
delivery, started when the attempt settles, is given back, or its lease lapses and it's claimed again), so that attempt
is recorded once with its endpoint's answer and the replay still gets its whole `Attempts`, under the same `webhook-id`.
The audit's trigger is proved as the module makes it (origin or always, the module's function, after each row inserted,
no condition, no constraint trigger), not by name. One predicate (`EventFacts.PublishedOf`) says which operation's own
event a tenant can be sent; the audit's writer publishes by it and a subscription is validated by it, so a platform,
unscoped, parent-level or every-holder write is no longer subscribable. A delivery operation declaring `Holders.Any`, or
made held to a holder, refuses the start; one made held for a given delivery is recorded unsent, and the dispatcher
refuses a webhook send whose resolved scope holds a holder before its handler runs. `WebhookDeliveryState.Unknown` is
what a Host shows for a state a newer release wrote. An invitation delivery no job may run (`Idempotency.None`, a stream)
refuses the start for either option. `dotnet levee dev` runs a present Tool and holds it by the module versions it
installed, not by the text of its source. LEVEE004's message names `IWebhooks` for `levee_webhook_*`.

**Why:** each passed its start check and failed as it ran: a replay reset the claim of a send in flight, losing its
record; a same-named trigger that fired for no ordinary write passed; a tenant could subscribe to names no write of its
would ever carry; a delivery reaching every holder could never open its delivery; an unrepeatable invitation delivery was
refused at its first enqueue; a Tool whose install call was spelled through an alias never ran. An older Host reads a
newer install during a rollout, so a fourth state must not read as pending.

**Not taken:** serializing replay behind a row lock held across the send (it would hold a lock for the whole HTTP call);
resetting the claim on replay and accepting a lost record; a holder check inside `IWebhooks.SendAsync` only (it runs after
the handler started); refusing the whole-scope holder for every `within` send (Identity's reads and guest promotion pass a
partition and may hold one); reading the Tool's source more cleverly (no text reading sees what a referenced project does);
mapping an unknown state to `Failed`.
