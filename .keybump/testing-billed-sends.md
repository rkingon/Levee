---
bump: minor
---

## Levee.Testing
- **`LeveePostgres.BilledSendsAsync(scope)` reads a scope's billed sends** in a pipeline test, as the `BilledSend` an
  `IBilledSends` read gets, read as the app's role and held to that scope by row-level security: no SQL on Levee's
  table as the owner ([decision](docs/decisions/levee-testing-reads-a-scopes-billed-sends.md)).

## Levee.EntityFrameworkCore
- **`IBilledSends` and Levee.Testing's reader read a send's record one way**, so a test reads back what a handler does.

## Levee.Http
- **A billed action's brief names `LeveePostgres.BilledSendsAsync`** for a pipeline test's read of its sends.

## Levee.Cli
- **`dotnet levee new`'s `PipelineFixture` has `BilledSendsAsync(tenant)`**, the tenant's billed sends read as above.

## Docs
- [Testing](docs/testing.md#what-the-database-holds) and [Vendor calls](docs/providers.md#testing-an-adapter) read a
  pipeline test's billed sends with `BilledSendsAsync`.
