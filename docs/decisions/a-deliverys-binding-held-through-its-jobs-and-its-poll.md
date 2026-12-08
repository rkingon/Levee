---
status: built
release: 0.11.0
from: a consumer
---

# A delivery's binding held through the jobs its handlers enqueue and its poll's hook

Built: a job a delivery's handler enqueues, and a process one starts, keeps the binding the delivery was accepted under and
runs held to it: what its handler or its steps send (another job enqueued included) is refused `scope.violation` outside
that scope, partition, parent or the platform's level, whatever the policy lets its caller reach, and one sent as anyone
but its caller is refused before it runs, as a delivery's own handler's is. A job whose operation declares a discard is
held the same through its end: its run, and its discard, sent now or settled later from the end Levee keeps, which records
the binding too. A poll's hook is held as a delivery's hook is: a Composition service it calls that sends as its own is
refused before that send runs.

**Why:** 0.10 held the enqueue to the binding, but the job ran later as its caller restored afresh, unbound, so what its
handler sent was held by the access policy alone; a process a platform's delivery started wasn't even confined to the
platform's level. `PollAsync` ran outside the guard `DeliverAsync` runs in.

Not taken:
- **Holding a job's binding in the database:** it's the dispatcher's, as a delivery's handlers' sends are; the job's row
  holds its enqueuer and its target scope as before.
- **Levee's invitations:** an invitation a delivery's handler writes is held there, but its email goes out as the
  platform's `InvitationSender`, through the app's Unscoped delivery operation, held by the policy alone as every
  tenant's invitation is.
- **An access policy's or an admission's own reads:** a check runs as no call for every caller and may read as the system
  to decide; it isn't held to the delivery's caller.
- **A job or a process a delivery enqueued before the upgrade:** it carries no binding, and runs as it would have.
