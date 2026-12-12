---
bump: minor
---

## Upgrading
- **An app's own `MapHealthChecks` now runs Levee's checks too**: Levee.EntityFrameworkCore, Levee.Oxbow and
  Levee.Identity register theirs with ASP.NET Core's health checks as they're added, so an endpoint the app already maps
  answers Unhealthy (503) while a role the Host connects as can't reach the database. Map
  `app.MapLeveeHealth().AllowAnonymous()` in its place ([a Host's health](docs/deploying.md#a-hosts-health)).

## Levee.AspNetCore
- **`app.MapLeveeHealth(prefix = "/health")`:** `/health/live` answers while the process does, running no check;
  `/health/ready` runs every health check, Levee's and the app's. Each answers its status alone, never cached; it sets
  no authorization, so an orchestrator's Host says `.AllowAnonymous()`.

## Levee.EntityFrameworkCore
- **Readiness for each role the Host connects as** (the app's context, a separate context, Oxbow's, a drain's): a
  statement run as its login on each probe, its connection judged as an operation's is (verified TLS, its login's
  ceiling). Unhealthy while it doesn't answer, healthy again once it does.

## Levee.Oxbow
- **Readiness of the queue, in a process that works it:** Oxbow's worker grants and the worker policy as the jobs role
  holds them, and each queue it works refreshed within 25 minutes (Unhealthy); the queue's leader lapsed past its
  15-second lease (Degraded).

## Levee.Identity
- **Readiness of sign-in:** its store's tables as the identity role reaches them (Unhealthy); its sweep failed here, and
  not completed since, or ending no turn in 20 minutes (Degraded).

## Levee.Cli
- **`levee new`'s Host maps `app.MapLeveeHealth().AllowAnonymous()`** in every shape, Levee.AspNetCore referenced by an
  MCP-only Host too.

## Docs
- **[Deploying](docs/deploying.md#a-hosts-health):** a Host's health: what liveness and readiness ask, Unhealthy and
  Degraded, the orchestrator's probes, and keeping them off the public address.
