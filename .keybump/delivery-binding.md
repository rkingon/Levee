---
bump: major
---

## Upgrading
- **Run `LeveeSchema.Upgrade` before a Host whose jobs declare a discard starts:** a job's end keeps the binding of the
  vendor's delivery that enqueued it, and a schema from before it keeps none, so such a Host doesn't start until it's
  upgraded.
- **Upgrade every process that works a queue before any that enqueues:** an earlier worker ignores a job's binding and
  runs it as it would have. A job or a process a delivery enqueued or started before the upgrade carries none either; let
  it drain, or cancel it, before relying on the hold.
- **A job or a process a delivery enqueues or starts that wrote outside the delivery's binding is now refused**
  `scope.violation` as it runs, and one that sends as another caller (a Composition service sending as the system) throws,
  as the delivery's own handler's does. Send what the delivery may do from the delivery, or as the platform's own work.
- **A unique job's key now includes the binding of the delivery that enqueued it:** an equal job enqueued by no delivery
  is another job.

## Levee
- **A delivery's binding is held through the jobs its handlers enqueue and the processes they start**, as they run:
  what their handlers or steps send, a job they enqueue next and a discard of their end included, refused
  `scope.violation` outside the scope, partition, parent or platform level the delivery was accepted under
  ([guide](docs/inbound.md#processed-as-the-connection),
  [decision](docs/decisions/a-deliverys-binding-held-through-its-jobs-and-its-poll.md)).
- **A poll's hook is held as a delivery's hook is:** a Composition service it calls that sends as its own is refused
  before that send runs, and so is one from a task a delivery's or a poll's hook left running
  ([guide](docs/inbound.md#polled)).

## Levee.Oxbow
- **A job or a process a delivery enqueued or started keeps the delivery's binding**, in its envelope and its end.

## Levee.Analyzers
- **LEVEE004 refuses SQL that sets `levee.job_bound`**, the binding a job's end keeps.
