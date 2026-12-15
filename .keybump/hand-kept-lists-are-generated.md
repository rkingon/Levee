---
bump: patch
---

## Docs
- **The package tables and the API page list the packages in one order**: core, the modules, their Host sides, the other
  libraries, then the tool, by name in each.

## Repository
- **The lists a new project was added to by hand are generated:** `Levee.slnx`, the package tables, the API page's
  packages and CI's test steps are rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests` from what each
  project declares (a test project's job is its `<LeveeTestLane>`), and the CLI's brief and the Docs tests' references
  find every package themselves; a conflict between two branches adding a project is resolved by regenerating.
- **CI runs every suite on each Postgres version it tests with that version named**, where the integration and Sample
  suites weren't told it.
- **The SQL-state inventory sees every module Levee ships**, loaded by name, and reads a raised state however its SQL
  spells `ERRCODE`.
