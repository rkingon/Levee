---
bump: minor
---

## Upgrading
- **The events module is at version 3:** where the app declares drains, the Tool installs the modules
  (`LeveeSchema.Modules(LeveeComposition.Modules)`) and a drain's grants before a 0.22 Host starts, as every deploy does;
  a 0.21 Host drains beside it ([From 0.21 to 0.22](docs/deploying.md#from-021-to-022)).

## Levee.Events
- **An event its drain refuses no longer holds back the stream:** a drain that throws a refusal (an
  `OperationFailedException` whose error isn't transient, `access.denied`, `input.invalid`) has its batch sent again an event
  at a time, the refused event rejected with the error's code and message and the rest taken, where the batch was retried
  forever before ([An event a drain always fails on](docs/events.md#an-event-a-drain-always-fails-on)).
- **`DrainOptions.Attempts`:** a cap on a batch's transient failures in a row (null, never, by default), counted on the
  drain's cursor; at it, the batch is sent an event at a time, and an event failing alone while the rest is taken is
  rejected. A batch none of whose events is taken is retried whole, however long.
- **A rejection is counted by what rejected it:** `levee.events.rejected` carries `levee.rejected_by` (`drain`, `refused`,
  `attempts`, `unplaceable`), and the observed side's rejections are logged as the committed side's are.

## Levee
- **`OperationFailedException(Error)` is public:** a drain sending each event as an operation rethrows a failed result,
  `throw new OperationFailedException(sent.Error)`, with no inner exception to invent; a refusal rejects that event, a
  transient failure retries the batch. `Result<T>.Value` still throws `InvalidOperationException` on a failed result.
- **`EventBatch.Id` of an event sent alone** is `{drain}.{source}.alone.{event}`, never the whole batch's.

## Docs
- **[A drain rejects what it can never deliver](docs/decisions/a-drain-rejects-what-it-can-never-deliver.md)**, built.
