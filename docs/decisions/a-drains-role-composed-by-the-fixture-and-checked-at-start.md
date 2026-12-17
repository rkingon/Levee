---
status: built
release: 0.17.0
from: a trial
---

# A drain's role composed by the fixture and checked as a Host starts

Built ([Product events](../events.md#product-analytics), [the drains' role](../postgres.md#the-drains-role)): a pipeline
test's database makes the drains' role and grants it wherever its `Modules` hold one a drain reads (Levee.Events, found by
what its schema declares for a drain's role, never by name): `drain` unless `LeveePostgresOptions.DrainRole` names another,
its login in `LeveePostgres.Settings`, refused before anything starts where it's the fixture's app or jobs role. A Host
composing a drain asks, as each drain's role, for what `LeveeSchema.DrainGrants` gives it (usage on the schema, the audit's
reads and the role's own policy on each, with no restrictive one narrowing it, each privilege the events module declares on its tables, its replay's functions)
and doesn't start without it, nor where the drain's login is unset or its role can't connect: each refusal names the
Tool's step (`LeveeSchema.Roles(..., drain)`, `DrainGrants` after Levee's grants) and the fixture's option. The docs' Tool
makes and grants the role where the Hosts name the login.

Since 0.18.0 the fixture makes the drains the app declares (`LeveePostgresOptions.Plan`, `LeveeOwnerPlan`'s drain
logins, granted by `LeveeSchema.Drains` as the Tool grants them), or the role `DrainRole` names by hand, and none from the
modules it composes: what its schema declares for a drain's role says a drain may read, not that the app has one, and
`dotnet levee dev` and the Tool stopped reading it so ([a module composed by its
references](a-module-composed-by-its-references.md)). Each refusal names `Plan`.

Not taken:
- **`LeveeSchema.Modules(...)` granting the drains' role:** the module can't name it ([a module from a
  package](a-module-from-a-package.md)), and run there, before Levee's grants, `DrainGrants` couldn't refuse the runtime
  role, which `Grants` names.
- **One owner entry point taking every role's name and running every grant in order:** it would move the Tool's whole
  shape for one role, where sign-in's store's role is made and granted the same way; the Tool still names the role it
  connects as, so the step it saves is one line.
- **A `drain` login every deploy makes:** the role is a login whose password the app's secret store sets, and an app that
  drains nothing would carry it.
- **Telling a test apart in the data source's own message:** nothing there knows it's a test; the drain's own refusal names
  both the deploy's step and the fixture's option.

**Why:** a trial's pipeline fixture composed Levee.Events and its Host failed to start on `Postgres:Logins:drain:Username`,
pointing at `dotnet levee dev`, not at the fixture; and a Tool that left out the drains' grants started a Host whose
drain failed on its first cursor, on a permission error that named no step.
