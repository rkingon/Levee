---
status: built
release: 0.22.0
from: a trial
---

# A drain rejects what it can never deliver, rather than retrying its batch forever

Built: an event its drain fails on with a refusal (an `OperationFailedException` whose error isn't transient: the app's
policy refusing it, `access.denied`; `input.invalid`) has its batch sent again an event at a time, at once: the event
refused is rejected (recorded in `levee_event_rejected` with the error's code and message, logged, counted on
`levee.events.rejected` with `levee.rejected_by`), the rest taken, the stream after it never held back. A transient failure
is retried whole, as before, unless the drain caps its attempts (`DrainOptions.Attempts`, null by default): at the cap the
batch is sent an event at a time, and an event failing alone while another of its batch is taken alone is rejected. The
batch in flight's failures in a row are counted on its cursor (the events module's version 3), reset as the next batch is
read, whichever worker reads it; a batch last sent an event at a time is sent so again, each event under the id it had, and
an effect that may have acted is never rejected for its failure. The observed side does the same in its process; a replay rejects a lone event refused
([An event a drain always fails on](../events.md#an-event-a-drain-always-fails-on)).

**Why:** a consumer's drain dispatched each event, and one event's operation was refused by its policy every time: the
drain threw, the batch stayed in flight, and every event after it waited behind it (a CI run hung 26 minutes before anyone
found it). Rejecting it was the app's to remember (`ProductEventsRejectedException`), and nothing said so until the stream
stopped. A refusal is the error saying sending it again can't help, which jobs already act on, so a drain acts on it too.

Not taken:
- **A transient cap on by default:** a receiver that's down fails every event, and one recovering by halves fails some;
  an event sent alone is a batch of its own id, so a receiver deduping by batch could hold it twice. Retrying whole forever
  is the delivery contract drains shipped with; giving up on an event is the app's to choose. Even capped, a batch none of
  whose events is taken is the receiver's outage, never an event's.
- **An effect that may have acted (`effect.may_have_acted`) as a refusal:** it's an operator's to settle, and sent alone it
  would reach the receiver under a key it hasn't seen.
- **`Result<T>.Value` on a failed result answered as a refusal in a drain:** it throws `InvalidOperationException`, a
  bug's, and reading a bug as a refusal would reject events silently. A drain sending each event as an operation rethrows
  the failed result's error, `throw new OperationFailedException(sent.Error)`, `OperationFailedException(Error)` public
  from a trial for it, with no inner exception to invent.
- **A replay's batch of several refused events split up:** a replay is kept whole as it was taken so a lost answer
  delivers exactly it again; splitting it would need the shape it was sent in kept. A lone event refused is rejected again;
  several wait, and the owner drops the one refused from what was asked.
