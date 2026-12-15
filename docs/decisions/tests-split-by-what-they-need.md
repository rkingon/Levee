---
status: built
release: 0.15.0
from: the maintainer
---

# Tests split by what they need: unit, pipeline and browser

Built ([Testing](../testing.md#three-test-projects)): three test roles in place of the one `Test` role, each a project of
its own, so where a test goes is a build guarantee rather than a trait convention that drifts.

- **`UnitTest`:** pure code (the domain's rules, a handler's logic, a contract's shape), run before every commit. A unit
  project that reaches `Levee.Testing`, Testcontainers, Npgsql, EF Core (any provider, in-memory and SQLite included),
  another database client, Oxbow, `Microsoft.AspNetCore.Mvc.Testing` or Playwright fails the build, with its Fix: move
  the test to the pipeline project (the browser project, for Playwright) (LEVEE193). What it reaches is judged by name,
  wherever it comes from: its own references, a project's it references (a TestSupport carrying a `PipelineFixture`, an
  Adapter whose context brings EF Core, each named in the message), and what its run loads, which the build passes the
  analyzer (`LeveeRuntimeReferences`), so a package a referenced project keeps out of the compile is still seen. It
  references no Host, Composition or Tool (LEVEE002), and composes nothing.
- **`PipelineTest`:** operations sent through the `Dispatcher` of the Host's own composition, on Postgres as the app's
  role. LEVEE127 holds it, whether it references Levee.Testing or not; a secondary one
  (`<LeveeSecondaryTests>true</LeveeSecondaryTests>`) is still exempt. It references no Playwright (LEVEE194).
- **`BrowserTest`:** a web's pages, through `WebApplicationFactory` against the platform stubbed on the wire, and in
  Chromium with Playwright.
- **`TestSupport` stays:** what several test projects share, which a unit project may reference while it carries none of
  what LEVEE193 refuses, and may not when it does.
- **The one `Test` role** is refused with what it was split into (LEVEE001), by the build before it compiles, so a
  project that references `Levee.Testing` is told that first.
- **`dotnet levee new`** scaffolds `tests/<Name>.UnitTests` and `tests/<Name>.PipelineTests`; `generate web` (and
  `new --web`) adds `tests/<Name>.BrowserTests` with the first web, holding each web's page tests and a Playwright test of
  its home page, which skips where Chromium isn't installed unless `LEVEE_BROWSERS=required`. `generate form`, `action` and
  `live` write their tests there too, making it for an app that has none. `generate operation` and `generate adapter`
  write theirs in the pipeline project.
- **The pipeline project runs in parallel:** its `PipelineFixture` is the run's (an xunit assembly fixture), one container
  and one Host, each test on a tenant of its own, the classes in parallel. Where they share more than the database (a wire
  the fixture fakes, whose answers are taken in turn, or a run over every tenant), the classes join the fixture's own
  collection and run one at a time (`[Collection(PipelineFixture.Shared)]`, as the docs' app does). `generate operation`
  in an app still on a collection fixture writes its test into that collection.
- **The guide shows the hook and CI** (the scaffold has neither): a pre-commit hook running the unit project alone, and
  CI running the pipeline and browser projects as jobs of their own.
- **Adopted:** the Sample gains `Sample.UnitTests` beside its pipeline tests, the docs' app `Examples.UnitTests`, and
  Levee's own suites each declare their role (`Levee.Web.Tests` browser, the rest pipeline: they compose the pipeline or
  start a host).

**Why:** unit tests run before every commit, so they must be fast: no Docker, no SQL, no Host. Pipeline and browser tests
run in CI. Separate projects make that a build guarantee. Faking the database is refused on purpose: EF Core's in-memory
provider and SQLite run no row-level security, so a test that passes on one proves nothing about isolation, and anything
touching persistence belongs in the pipeline project.

Not taken:
- **A host started in a unit test's own code refused (a Kestrel of a fake service):** the app's Host is already out of a
  unit test's reach (no Host, Composition or Tool, no `WebApplicationFactory`), and a fake served on loopback is a fake, not
  the app; a rule judging any host's start would refuse ordinary framework code.
- **Test destinations found by evaluating each project's role:** every role the CLI looks for is read from the project's
  own file, as the scaffold, the generators and the guide all write it; a browser project at the conventional path that
  declares another role, or two that are neither conventional, are refused rather than guessed.
