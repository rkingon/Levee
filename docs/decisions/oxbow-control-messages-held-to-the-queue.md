---
status: declined
release: 0.8.0
from: an audit
---

# Oxbow acts on a control message any role can send

Declined: Oxbow's to change, not Levee's, and Oxbow changed it in 1.2.1, which Levee takes from 0.20.1. Postgres grants
no privilege on a `NOTIFY` channel, so any role that connects (the app's runtime role included) can send on
`oxbow_control`, and Oxbow's workers through 1.2.0 acted on what it said: cancel a running job, pause or resume a queue.
Levee refuses SQL of the app's own that notifies or listens on Oxbow's channels (LEVEE022), and the app's role reaches
nothing of `oxbow_queue` or a running job's row, but a notification sent by code the build can't see still landed.

Oxbow 1.2.1 treats a cancel, pause or resume notification as a prompt and acts only on durable state, which the app's
role can't write directly (Levee's cancel functions write the mark as their owner, held to the caller's scope): pause
and resume re-read `oxbow_queue.paused_at` for the queue named; cancel re-reads the job and acts only when its row
carries the `cancel_attempted_at` for the attempt it's running, which its client's `CancelAsync` and `CancelManyAsync`
(and Levee's `levee_oxbow_cancel_job`) write in the transaction that notifies, so the mark is there when the
notification is delivered at commit, and a notification naming a job no one asked to cancel does nothing. It holds once
every node that works the queue runs it: a 0.20.0 Host, on Oxbow 1.2.0, still acts on the notification alone.

**Why:** Oxbow is a package of its own, usable without Levee and released apart from it, so its workers' trust in a
notification is Oxbow's to change; Levee holds what it can see (LEVEE022, and no grant on Oxbow's tables to the app's role).
