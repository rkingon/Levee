---
status: built
release: 0.17.0
from: an audit
---

# The lists every new project was added to by hand, which conflicted on every module's merge

Each is derived from what a project already says in its own folder, and the committed ones are generated pages
([Generated pages](../contributing.md#generated-pages)), rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests`
and held by a test, so a conflict is resolved by regenerating:

- **`Levee.slnx`**: every project git doesn't ignore, in the folder its path names. `Levee.Fixtures.Plans`, the one
  project the hand-kept solution left out, is in it: it builds alone, and nothing in the repository is left out.
- **The package tables and the API page**: in one order, by a group each package's own declarations give it (core, a
  module for `[assembly: LeveeModule]`, a Host side for `[assembly: LeveeModuleHost]` named `<Module>.Host`, the other
  libraries, the tool), then by name. The API page is every library, each held to have its `PublicAPI.*.txt` files and its
  XML docs, so a package the page's tests don't reference fails rather than leaving a smaller page.
- **CI's test steps**: each test project names its job in its own csproj (`<LeveeTestLane>`); the workflow's steps are
  generated, each project run once, in its own job.
- **The CLI's brief**: every packable library beside the tool, asked of each project's own build.
- **Test inventories**: the dispatcher's catalog test reflects the operations its assembly declares; the snippet tests
  tell a module's Host side by its attribute; the SQL-state inventory loads every package Levee ships by name, rather than
  seeing only what other tests had loaded.

Not taken:
- **Group metadata in each csproj:** a second declaration of what `[LeveeModule]` and `[LeveeModuleHost]` already say,
  which could disagree with them.
- **CI discovering test projects as it runs:** a script evaluating projects on every run, where a generated block is
  read in the workflow and reviewed in its diff.
- **The solution from `git ls-files` alone:** a project not yet added would be missed when its author regenerates;
  untracked files git doesn't ignore are included.

**Why:** a list that every new project must be added to is a merge conflict for every pair of branches adding one, and
a list that can silently miss one (the solution missed a fixture, CI two Postgres versions for two suites, the
SQL-state test every module no other test loaded) holds less than it claims.
