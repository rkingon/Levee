---
status: open
release: 0.0.1-alpha.5
from: an audit
---

# Oxbow acts on a control message any role can send

Postgres grants no privilege on a `NOTIFY` channel, so any role that connects (the app's runtime role included) can send
on `oxbow_control`, and Oxbow's workers act on what it says: cancel a running job, pause or resume a queue. Levee
refuses SQL of the app's own that notifies or listens on Oxbow's channels (LEVEE022), and the app's role reaches
nothing of `oxbow_queue` or a running job's row, but a notification sent by code the build can't see still lands.

The change belongs in Oxbow: treat a control notification as a hint and act only on durable state, which only the
jobs role can write. Pause and resume would re-read `oxbow_queue.paused_at` for the queue named; cancel would re-read
the job and act only when its row carries the `cancel_attempted_at` its client's `CancelAsync` and `CancelManyAsync`
already write before they notify, so a notification naming a job no one asked to cancel does nothing.

**Why:** open, since Oxbow is its owner's own package, released apart from Levee; Levee doesn't change it in this release.
