---
status: open
release: next
from: a trial
---

# A Host refused as it starts logs the database's connection failing beside the refusal

Open, in part. A check made once the Host listens (third-party clients' words,
[LEVEE154](../rules.md#levee154-an-access-word-is-described-once-where-its-declared)) refuses by throwing from
`StartedAsync`, and .NET then disposes the Host without stopping it: work begun as it started meets a container being
disposed, and EF logs each such open as a connection's failure (`Database.Connection[20004]`, its exception left off the
line), which reads as the cause. Sign-in's sweep now waits for the Host to have started, so a refused Host never sweeps.
Oxbow's producers still start in its `StartAsync`, so a refused Host can begin a due job (Levee's own
`levee_process_keys` and `levee_job_ends` among them) and abandon it; what's open is Oxbow starting its producers,
elector and completer once the Host has started, its schema still checked as it starts, in an Oxbow release Levee then
takes.

**Why:** a refusal is the instructions, and a line beside it naming the database hides it; a Host refused at start
should have done no work, a job's attempt included.
