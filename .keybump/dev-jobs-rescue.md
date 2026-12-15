---
bump: minor
---

## Upgrading
- **Oxbow 1.2.0:** `Levee.Oxbow` and `Levee.Testing` take it; an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or
  `Oxbow.DataProtection` pins 1.2.0. No schema change ([deploying](docs/deploying.md#from-015-to-016)).

## Levee.Cli
- **`dotnet levee dev jobs retry <id>` rescues a stuck job:** a running one quiet for two minutes is asked of Oxbow's
  rescuer for the attempt read (`POST /jobs/{id}/retry?attemptedAt=`, answered 202), and the app's leader applies it on
  its next pass; one heard from lately, or on a newer attempt, is still refused. A job shows `rescueRequestedAt` while
  the request stands ([jobs](docs/dev.md#jobs)).
