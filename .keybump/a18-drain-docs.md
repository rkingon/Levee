---
bump: major
---

## Upgrading
- **A pipeline test's database makes the drains the app declares, no longer the modules it composes:**
  `LeveePostgres.StartAsync` made a `drain` role and granted it wherever `Modules` held Levee.Events. Now a fixture whose
  Host declares a drain sets `Plan = LeveeOwnerPlan.Of(registered)` beside `Modules` (`registered` the Composition's
  registration on a collection of its own, `new ServiceCollection().Add<YourApp>(configuration, environment)`, as the
  Tool calls it), and one whose drain reads on `d.ConnectionString = postgres.Drain` sets `DrainRole = "drain"`. A Host
  given neither doesn't start, its drain's check naming `LeveePostgresOptions.Plan`.

## Levee
- **An app composing no module of Levee's holds an owner's plan of no drain:** `LeveeOwnerPlan.Of` refused its
  registration as holding no composition, so the scaffold's Tool, with a Composition and no module, stopped at its
  first deploy; it now reads no drain and grants none.

## Levee.Testing
- **`LeveePostgres` makes and grants only the drains the app declares:** `Plan`'s drain logins, or the role `DrainRole`
  names by hand; a module a drain reads, composed alone, makes no role and grants nothing, as the Tool and
  `dotnet levee dev` grant. The scaffold's pipeline fixture, with a Composition, reads its `Plan` from the Composition's
  registration as its Tool does.

## Levee.Events
- **A drain's start checks name the Tool's 0.18 grant:** a drain's role lacking its grants, or shared with another of
  the app's connections, is refused with `LeveeSchema.Drains(<YourDrainRoles>)` from `LeveeOwnerPlan`'s drain logins as
  the fix (`LeveeSchema.DrainGrants` for a drain kept on a connection string), and in a pipeline test
  `LeveePostgresOptions.Plan`.
- **The docs name the Tool's 0.18 grant for drains:** the events and Postgres guides said the Tool grants a drain's role
  with `LeveeSchema.DrainGrants(drain)`; they now give `LeveeSchema.Drains(roles)` from the drains the app declares
  (`LeveeOwnerPlan.Of(registered).DrainLogins`), with `DrainGrants` kept for a drain granted by hand.
