---
bump: major
---

## Upgrading
- **The one `Test` role is split, and refused (LEVEE001):** set the app's test project to `<LeveeRole>PipelineTest</LeveeRole>`
  (its operations sent through the `Dispatcher` on Postgres), move tests of pure code into a project of their own,
  `<LeveeRole>UnitTest</LeveeRole>`, which may reference nothing that reaches a container, a database, the Host or a browser
  (LEVEE193), and a web's tests into `<LeveeRole>BrowserTest</LeveeRole>`, which `dotnet levee generate web`, `form`, `action`
  and `live` make when an app has none. A PipelineTest project is held to what the catalog declares (LEVEE127) whether it
  references `Levee.Testing` or not. A pipeline fixture that's a collection's stays one; making it the run's
  (`[assembly: AssemblyFixture(typeof(PipelineFixture))]`, no `[Collection]` on the classes) runs the classes in parallel
  ([three test projects](docs/testing.md#three-test-projects)).

## Levee.Analyzers
- **Tests split by what they need** ([its decision](docs/decisions/tests-split-by-what-they-need.md)): `UnitTest`,
  `PipelineTest` and `BrowserTest` roles. A unit test that reaches `Levee.Testing`, Testcontainers, Npgsql, EF Core (its
  in-memory and SQLite providers too), another database client, `WebApplicationFactory` or Playwright, by its own references,
  a project's it references or what its run loads, fails the build (LEVEE193); so does a pipeline test that references
  Playwright (LEVEE194). A unit test references no Host, Composition or Tool, and composes nothing.

## Levee.Cli
- **`dotnet levee new` scaffolds `tests/<Name>.UnitTests` and `tests/<Name>.PipelineTests`**, the pipeline's fixture the
  run's, so its classes run in parallel, each test on a tenant of its own; a web adds `tests/<Name>.BrowserTests`, its page
  tests and a Playwright test of its home page. The brief's index names the three
  (`dotnet levee brief --need a-test-in-the-project-for-what-it-needs`).

## Docs
- **[Three test projects](docs/testing.md#three-test-projects):** what each holds, the pre-commit hook running the unit
  tests alone, and CI running the pipeline and browser tests as jobs of their own.

## Repository
- **Levee's own tests declare their roles:** `Sample.UnitTests` and `Examples.UnitTests` hold the fixtures' pure tests; the
  docs' app's pipeline tests run in parallel, those sharing a faked wire or running over every tenant in one collection.
