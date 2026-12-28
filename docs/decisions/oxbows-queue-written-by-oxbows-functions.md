---
status: built
release: 0.27.0
from: the maintainer
---

# Can Oxbow insert, cancel and retry a job from SQL, so Levee writes no SQL of its own on Oxbow's queue?

Built: Oxbow 1.3's schema version 4 adds `job_insert`, `job_cancel` and `job_retry`, its client's insert, cancel and retry
of one job as SQL functions, notifying in the caller's transaction as its client does, and Levee's SQL calls them wherever
it wrote the queue by hand: the inbound module's webhook, poll and socket jobs, a write's cancel of a job, and staff's retry
and cancel. Levee keeps its own checks before each call (the job's kind, its scope and holder, the execution staff saw, a
discard's attempts) and the answers its callers see. A delivery's job and a staff retry now wake their queue as they commit,
where the hand-written insert and update sent no NOTIFY and an idle queue left them waiting for its poll. `OxbowWritesTests`
refuses SQL of Levee's that writes the job table or names Oxbow's channels again; Levee's reads of the queue, its trigger,
column and policies on the job table are its own and stay.

**Why:** what a write to Oxbow's queue must do with it (its notifications, its states, its unique keys, its counters'
ceiling) is Oxbow's to know, and changes with Oxbow; SQL of Levee's that repeated it drifted from it, as the missing wake
showed. Version 4 is applied before the modules and the grants, which refuse a queue without it, as a Host's start does
([From 0.26 to 0.27](../deploying.md#from-026-to-027)).
