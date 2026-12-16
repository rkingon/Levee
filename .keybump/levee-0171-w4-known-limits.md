---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads a launch profile's environment as the process is handed it:** each `%NAME%` expanded from
  what it's started with, and an empty `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT`, alone or beside another, an
  environment named nothing, never Development: a Host handed one is given neither the database nor the collector, and
  `dev signin` arms for the client the web runs with, or asks for `--client` where it can't say. What dev sets for a
  process is unchanged ([Known limits](docs/dev.md#known-limits)).
- **`diagram` reads a table raw SQL may have dropped soundly:** a call under a branch no longer lists it again, nor
  first lists a table only it names, and EF's `CreateTable` after the SQL lists it afresh; a `create table if not
  exists` after SQL it can't read leaves what's on the table unknown.
- **`diagram` reads `Sql(LeveeSchema.CredentialLeads(...))` as Levee's own:** a context whose migration writes its
  credential leads, as [the guide](docs/sign-in.md) has it, has its tables counted; the Examples app's architecture
  page lists its tables.

## Levee.Identity.Host
- **Dev sign-in's start check asks an `AudienceValidator` of the app's of a token:** one the dev provider issues the
  client, as its handler would hand it (`JsonWebToken`, or `JwtSecurityToken` with `UseSecurityTokenValidator`); one
  that refuses it is still asked without one, as before.
