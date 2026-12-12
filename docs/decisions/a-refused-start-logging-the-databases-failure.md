---
status: built
release: 0.13.1
from: a trial
---

# A Host refused as it starts logs the database's connection failing beside the refusal

Built: a check made once the Host listens (third-party clients' words,
[LEVEE154](../rules.md#levee154-an-access-word-is-described-once-where-its-declared)) refuses by throwing from
`StartedAsync`, and .NET then disposes the Host without stopping it, so work begun as it started met a container being
disposed, and EF logged each such open as a connection's failure (`Database.Connection[20004]`, its exception left off
the line), which read as the cause. Now neither sign-in's sweep nor Oxbow's queues start work before the Host has
started: the sweep waits for it, and Oxbow 1.0.1, which `Levee.Oxbow` takes, checks its schema as the Host starts and
starts its producers, elector, maintenance and notifier once it has. An event drain still opens its database as it
starts, to place its cursor. A Host refused as it starts has taken no job (Levee's own `levee_process_keys`
and `levee_job_ends` among them), joined no queue and led nothing, and logs its refusal alone; a test holds it to that.

**Why:** a refusal is the instructions, and a line beside it naming the database hides it; a Host refused at start
should have done no work, a job's attempt included.
