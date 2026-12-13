---
bump: minor
---

## Levee.Http
- **Every provider says what it uses in development:** a stand-in by default, `[StandIn(typeof(<YourApi>))]` on a class
  implementing the generated `I<YourApi>StandIn`, one member per action (an action without an answer doesn't build),
  answering a value or a vendor's failure (`Vendor.NotFound()`, `RateLimited`, `Timeout`, `Down`, `BadAnswer`, `Refuses`,
  `Recorded`); or `[Provider(..., Dev = DevUses.Sandbox)]`, `Local`, `Off` (every action fails as the vendor down),
  `Drop` (every action answered as sent, nothing sent, logged with its secrets left out) or `Real` with a `Because`
  ([in development](docs/providers.md#in-development)). Answered at the transport's edge, so timeouts, retries, once
  markers, billed records and logs run as they do for the vendor; named scenarios per run. In a Host whose environment
  is Development alone: a Host handed a run's choices anywhere else refuses to start.
- **A pipeline test's Host run as Development uses the stand-ins**; `AddLeveeVendorWire` still fakes a provider's wire,
  and nothing of Development's meets a faked one.

## Levee.Cli
- **`dotnet levee dev --real|--off|--record <provider>` and `--scenario <provider>=<name>`** choose per run, without
  code; `--record` sends through once with a development credential and keeps the answers in the checkout (gitignored,
  no credential kept) for the stand-in to replay ([providers in dev](docs/dev.md#providers)).
- **`dotnet levee generate adapter`** scaffolds the provider's stand-in.

## Levee.Analyzers
- **LEVEE205, LEVEE206, LEVEE207:** a provider declares what it uses in dev; `Drop` only where every action answers
  nothing; `Real` says why.
- **LEVEE020 refuses a stand-in registered by hand** (`StandInRegistry.Add`): the generated registration adds each
  `[StandIn]` class.
