---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# The scaffold's pipeline test, on `Levee.Testing`

`new` writes the fixture every app writes: the Host's own composition (`WebApplicationFactory<Entry>`), one fixture for
every pipeline test on `LeveePostgres`, migrated as the owner as the app's Tool migrates it, and one test sending the
scaffold's operation through the dispatcher as the app's role. The scaffold adds no Tool.

**Why:** In both trial runs, the agent wrote its own Testcontainers fixture (`new PostgreSqlBuilder`, its own owner and
runtime roles, migrations and grants) rather than use `LeveePostgres`, which the brief names but no scaffolded file
used; alpha.4's agent had used it when the scaffold's `AGENTS.md` named it. The Host's own composition means the test
runs what production composes and a fixture can't drift from it; `Entry` is the Host's own type, since every web Host's
top-level `Program` is public and unnamespaced. It's a collection fixture: one container and Host a run, each test in a
tenant of its own, rather than a database per class. The test runs as the app's role, since Levee's own start check
refuses to run as the owner. Held against what the trial apps needed: SQL files or EF migrations run as the owner
(`Migrate`), the app's grants after Levee's (`Grants`), a second container beside it (the fixture's own) all fit. Two
didn't, and were added: Oxbow's tables and grants, which every scaffolded Host needs and an app copied from the tool's
source (`Jobs`, from the definition `db schema --jobs` and `db grants --jobs` print; its tables and Levee's schema each
the fixture's or the app's migrations', `JobsSchema` and `LeveeSchema`), and a database named as the app's owner SQL
names it (`Database`). The trials' Tools ran their own SQL migrations, so the shape the fixture shows is `Migrate`,
whatever the Tool runs.
