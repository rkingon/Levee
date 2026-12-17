---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` evaluates a solution's test projects a few at a time:** each test project it may leave out of its
  first build is evaluated by a `dotnet msbuild` of its own, now at most as many at once as the machine has processors,
  where a solution of many test projects started them all together.
- **`dotnet levee dev --help` says which configuration a test project is evaluated under:** the one the solution's build
  gives it, from the solution configuration the environment's `Configuration` and `Platform` name (else MSBuild's
  default), as a `.sln` maps it or a `.slnx` leaves it unmapped; one whose configuration can't be read is built.

## Repository
- **Three tests no longer fail by timing:** the CLI's two suites whose apps build Levee's own projects run one at a time,
  after the shared pack; the polled children's tests hold the Host's own polls while they drive theirs; the examples'
  daily waitlist quota is tested inside one day's window, not across midnight UTC (and every quota-window wait floors
  the clock as the quota does). `shards.py` records why it compares shards by method.
