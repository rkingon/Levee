---
bump: patch
---

## Upgrading
- **From 0.15:** [From 0.15 to 0.16](docs/deploying.md#from-015-to-016) has what an app changes, in order: the tool and
  the packages, Oxbow's pin, what each provider uses in development (LEVEE205), its pipeline tests, then
  `dotnet levee dev`. No table changes; sessions and data carry over.

## Docs
- **[From 0.15 to 0.16](docs/deploying.md#from-015-to-016):** the upgrade, step by step.
- **[Sign-in in development](docs/sign-in.md#in-development) is 0.16's:** a code is read in `dotnet levee dev`'s inbox,
  the vendor's adapter captured; an outbox of the app's own is for a Host run without dev; external schemes are the dev
  provider's under dev, and anywhere else need what their handler asks for.
- **[What a pipeline fixture sets](docs/testing.md#you-write):** in a Host that registers Google, its client id and
  secret, without which every request is 500.
- **[Load](docs/benchmarks.md#load):** `--duration` is each cell's, how many cells each scenario runs, that nothing prints
  until it's done, and a four-and-a-half-minute first look at the pool.
