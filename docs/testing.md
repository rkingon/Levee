# Testing

<!-- guide: stub -->

## Levee decides

Tests split three ways. An aggregate is tested in memory; a handler directly, with fakes of its ports; the pipeline
against Postgres, since what it guarantees lives there. `Levee.Testing` starts one as production has it:

## You write

```csharp
await using var postgres = await LeveePostgres.StartAsync(new()
{
    Migrate = async (owner, ct) => { await using var db = new AppDbContext(Options(owner)); await db.Database.MigrateAsync(ct); },
    Sql = LeveeSchema.Isolation("notes", "tenant_id", "uuid"),
    Jobs = true,                                    // Oxbow's tables and grants, for an app that registers AddLeveeOxbow
});
// postgres.App: the app's role, for AddLeveePostgres<AppDbContext>(); postgres.Owner: past row-level security.
```

`Migrate` is the owner's, as the app's Tool runs it: EF's migrations, or SQL files over the owner's connection string.
`LeveeSchema = false` and `JobsSchema = false` leave Levee's schema and Oxbow's tables to it, each on its own. `Grants`
follows Levee's (and Oxbow's), and `Database` names the database as the app's own owner SQL does. A second container (a
mail sink) is the fixture's own, beside it. `dotnet levee new`'s `tests/<Name>.Tests/PipelineFixture.cs` starts the Host's
own composition on it (`WebApplicationFactory<Entry>`), one for every pipeline test, and sends the scaffold's operation
through the dispatcher.

## What holds it

To be written: what the scaffold's pipeline test proves (the Host's own composition, on Postgres as production has it),
and why a test runs as the app's role, never the owner. Test projects are held to no code rule, and nothing that ships
references them ([roles](reference/roles.md)).

## Your choice

To be written: what an app fakes (its ports) and what it never does (Levee's unit of work), and `RefuseUndeclaredErrors`
([Failures](failures.md#what-holds-it)).

## Not here

To be written.
