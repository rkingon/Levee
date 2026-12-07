---
status: declined
release: 0.8.0
from: an audit
---

# Oxbow acts on a control message any role can send

Declined: Oxbow's to change, not Levee's. Postgres grants no privilege on a `NOTIFY` channel, so any role that connects (the app's runtime role included) can send
on `oxbow_control`, and Oxbow's workers act on what it says: cancel a running job, pause or resume a queue. Levee
refuses SQL of the app's own that notifies or listens on Oxbow's channels (LEVEE022), and the app's role reaches
nothing of `oxbow_queue` or a running job's row, but a notification sent by code the build can't see still lands.

The change belongs in Oxbow: treat a control notification as a hint and act only on durable state, which only the
jobs role can write. Pause and resume would re-read `oxbow_queue.paused_at` for the queue named; cancel would re-read
the job and act only when its row carries the `cancel_attempted_at` its client's `CancelAsync` and `CancelManyAsync`
already write before they notify, so a notification naming a job no one asked to cancel does nothing.

**Why:** Oxbow is a package of its own, usable without Levee and released apart from it, so its workers' trust in a
notification is Oxbow's to change; Levee holds what it can see (LEVEE022, and no grant on Oxbow's tables to the app's role).
