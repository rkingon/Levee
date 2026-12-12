---
bump: patch
---

## Upgrading
- **An app that pins Oxbow's packages itself moves them to 1.0.1:** `Oxbow`, `Oxbow.EntityFrameworkCore` and
  `Oxbow.DataProtection`, the version `Levee.Oxbow` and `Levee.Testing` now take.
- **A test that starts a Host's hosted services by hand, not through the Host, says the Host has started for its jobs to
  run and sign-in's sweep to begin:** Oxbow 1.0.1 works its queues, and sign-in's sweep starts, once
  `IHostApplicationLifetime.ApplicationStarted` fires, which only the Host's own start does. Start the Host, or call
  `NotifyStarted()` on its lifetime (`Microsoft.Extensions.Hosting.Internal.ApplicationLifetime`) once the services have
  started.

## Levee.Oxbow
- **Oxbow 1.0.1: a Host refused as it starts begins no job:** `Levee.Oxbow` and `Levee.Testing` depend on Oxbow 1.0.1,
  where they depended on 1.0.0. Oxbow checks its schema as the Host starts and works its queues once it has started, so
  a check that refuses once the Host listens leaves a due job (Levee's `levee_process_keys` and `levee_job_ends` among
  them) untaken, and nothing is logged beside the refusal as the database's failure
  ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md)).
