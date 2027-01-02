---
bump: minor
---

## Levee.Oxbow
- **A process of an ended partition ends once with `scope.ended`,** never retried: checked before its body runs, and, running
  as the partition ends, stopped at the first unit it's refused in there, with nothing of that run after it. With a discard,
  its end is recorded refused, `scope.ended`, the discard not sent. A job of it, a scheduled one and a pending discard end
  once the same way, a retry by hand too ([A job in an ended partition](docs/jobs.md#a-job-in-an-ended-partition)).

## Levee
- **A process's step checks its partition before it acts** where the process is held to one, so a port's read or a long step
  doesn't follow another across the partition's ending; a read that fails snoozes the run, spending no attempt.
