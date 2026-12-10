---
bump: patch
---

## Levee.Oxbow
- **A job or a process cancelled by `IJobs.CancelAsync` as it runs is logged as cancelled,** at Information, never as
  Oxbow's failed attempt at Warning ([its decision](docs/decisions/a-cancelled-job-logged-as-cancelled.md)).
