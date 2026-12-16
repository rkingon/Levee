---
bump: major
---

## Upgrading
- **Every provider says what it uses in development, or the build stops:** LEVEE205 names each `[Provider]` of a project
  that ships with neither a stand-in nor a `Dev =`, which is every provider written for 0.15: a
  `[StandIn(typeof(<YourApi>))]` class beside it, a `Dev =` of the other five, or, for one whose every action delivers, each
  marked `[Delivers]` with its capture. A pipeline test's Host, run as Development, then answers a provider whose wire it
  doesn't fake as the provider declares ([deploying](docs/deploying.md#from-015-to-016)).

## Levee.Http
- **Every provider says what it uses in development:** a stand-in by default, `[StandIn(typeof(<YourApi>))]` on a class
  implementing the generated `I<YourApi>StandIn`, one member per action that isn't a delivery (an action without an
  answer doesn't build), answering a value or a vendor's failure (`Vendor.NotFound()`, `RateLimited`, `Timeout`,
  `Down`, `BadAnswer`, `Refuses`, `Recorded`); or `[Provider(..., Dev = DevUses.Sandbox)]`, `Local`, `Off` (every
  action fails as the vendor down), `Drop` (every action answered as sent, nothing sent, logged with its secrets left out) or `Real` with a `Because`
  ([in development](docs/providers.md#in-development)). Answered at the transport's edge, so timeouts, retries, once
  markers, billed records and logs run as they do for the vendor; named scenarios per run. In a Host whose environment
  is Development alone: a Host handed a run's choices anywhere else refuses to start.
- **A pipeline test's Host run as Development answers each provider as it declares**, its stand-in by default;
  `AddLeveeVendorWire` still fakes a provider's wire, and nothing of Development's meets a faked one.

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
