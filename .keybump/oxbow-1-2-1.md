---
bump: patch
---

## Upgrading
- **Oxbow 1.2.1:** an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` pins 1.2.1, which
  `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. Neither Oxbow's schema nor Levee's changes: no migration, and
  a 0.20.0 Host runs beside 0.20.1 on one database. A role that can't write the job's or queue's row (the app's runtime
  role) can't cancel a job, or pause or resume a queue, by a control message alone once every Host that works the queue
  runs 0.20.1; a 0.20.0 Host still acts on the message alone.

## Levee.Oxbow
- **A cancel, pause or resume notification acts only on what its row says (Oxbow 1.2.1):** Postgres checks no privilege
  on `NOTIFY`, so through 0.20.0 code running as the app's role, past what the build sees, could cancel a running job or
  pause or resume a queue with one. A node now reads the job's `cancel_attempted_at` or the queue's `paused_at` and acts
  on that; `IJobs.CancelAsync` and staff's cancel behave as before
  ([the decision](docs/decisions/oxbow-control-messages-held-to-the-queue.md)).

## Levee.Analyzers
- **LEVEE022's message on Oxbow's channels** says what a notification of the app's still does (prompts Oxbow's workers
  to read another tenant's jobs or queue), no longer that a control message cancels, pauses or resumes them.
