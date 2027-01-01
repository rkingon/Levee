---
bump: minor
---

## Upgrading
- **A sandbox's captured deliveries are swept once `UpgradeLeveeSchema` runs.** This applies only to an app that composes
  `Levee.Sandbox`: the jobs' sweep (and `LeveeSchema.SweepExpiredKeys`) removes the sandbox's expired captured
  deliveries only after this release's `migrationBuilder.UpgradeLeveeSchema()`. Until then they're hidden from every read,
  just not removed.

## Levee.Sandbox
- **New: a deployed sandbox** ([in a deployed sandbox](docs/providers.md#in-a-deployed-sandbox), [deploying](docs/deploying.md#a-sandbox)).
  Reference it from the project that declares the app's context, and run every Host in the environment named `Sandbox`.
  There, providers are answered by the same stand-ins and scenarios as under `dotnet levee dev`, every delivery is
  captured in the sandbox's database and never sent, and nothing reaches a real vendor. Its schema is installed by the
  Tool with the app's other modules, and reached by the runtime role through its functions alone; captured deliveries
  are kept a week. Without the package, `Sandbox` is an ordinary environment.

## Levee.Http
- **The sandbox's providers** ([why](docs/decisions/a-deployed-sandbox-answered-as-development.md)):
  - Answered as their declaration says: a stand-in, `Off` or `Drop`, or `Sandbox` and `Local` at what
    `appsettings.Sandbox.json` names.
  - Every `[Delivers]` action is captured, a Sandbox or Local provider's too. An Off provider's delivery fails as the
    vendor down and is kept as refused.
  - `DevUses.Real` is refused at start and on each call. A run's choices (`LEVEE_DEV_PROVIDERS`, `LEVEE_DEV_RECORDINGS`)
    refuse the start.
- **No real credential in the sandbox:** it refuses to start when a value is configured for a provider it stands in for
  or captures, in a source Levee registered. The sources are its key record (`AddLeveeKey`, a keyed client's id or
  secret) and the members a projected client reads (`AddLeveeClientCredentials<TSettings>`). The registration is never
  refused, and a projection whose members can't be told names the keyed overload as its fix.
- **A stood-in provider's kept answer is keyed by its generation,** read afresh at each lookup, so a reset is asked of the
  stand-in again on the very next read, on every Host.
- **Under `dotnet levee dev`, the collector holds the stand-ins' state** for every Host of the run: each provider's
  scenario and generation, and each test person's state. Each Host reads it over its own credential, a provider's
  generation never cached, so a worker Host and one `dotnet watch` restarted see what's current.
