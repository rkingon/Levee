---
bump: patch
---

## Upgrading
- **An upgrade's steps, in order, are on [Deploying](docs/deploying.md#upgrading):** the tool and the packages to one
  version (`dotnet nuget locals http-cache --clear` where a restore answers `NU1102`), what the release's notes ask of
  the app, the release's migration, the Tool as the owner before any Host rolls, then the Hosts. From 0.11.0, one
  migration upgrades Levee's schema then holds the aggregates again; from 0.12.0, there's none.
