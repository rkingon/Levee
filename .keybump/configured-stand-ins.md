---
bump: minor
---

## Levee.Http
- **Stand-ins outside Development, by configuration** ([outside Development, by configuration](docs/providers.md#outside-development-by-configuration),
  [why](docs/decisions/stand-ins-outside-development-by-configuration.md)):
  - In any environment that's neither Development nor Production, each provider's `Levee:Providers:<name>:Uses` (`StandIn`,
    `Real`, `Off` or `Drop`) and optional `Scenario` decide what its sends reach. Unset is `Real`, so nothing changes for
    an app that configures nothing.
  - A provider Levee answers itself there reads no key and fetches no token. Its deliveries are captured, never sent, and
    logged with their secrets replaced.
  - An unknown provider, way or scenario, a scenario without `StandIn`, a stand-in missing, `Drop` for a provider whose
    action answers something, or a credential configured for a provider Levee answers itself refuses the start. The
    registration itself is never refused.
- **Production refuses a provider configured other than `Real`,** or with a `Scenario`.
