---
bump: patch
---

## Upgrading
- **The Tool refuses a schema 0.18.0's upgrade didn't reach:** where a `Levee018` was recorded without
  `UpgradeLeveeSchema()`, the 0.18.1 Tool's `LeveeSchema.Grants` now fails the deploy with the Host's start refusal and
  its Fix (a new owner migration whose `Up` is `migrationBuilder.UpgradeLeveeSchema()`), before any 0.18.1 Host rolls;
  nothing its transaction ran is kept (the scaffold's modules and grants), so the 0.18.0 Hosts keep running until the new
  migration and the Tool run again. A schema the upgrade reached, or one made fresh, needs nothing.

## Levee.EntityFrameworkCore
- **`LeveeSchema.Grants` refuses a schema without 0.18.0's upgrade** (`levee_policies_read_once()` missing, the schema
  from 0.15.0 on), before it changes anything, as the Host's start would
  ([Postgres](docs/postgres.md#the-runtime-role)).

## Levee.AspNetCore
- **An authentication service or policy evaluator registered after Levee's** refuses the start with the Host's own
  composition in its Fix (its `AddLeveeHost` parts, `AddLeveeDevelopment()`), and each type's own lifetime:
  `AddScoped` for `IAuthenticationService`, `AddTransient` for `IPolicyEvaluator`. The evaluator's Fix says a request one of
  Levee's schemes answers maps no one where an evaluator of the app's evaluates the endpoint's policy, and leads with
  leaving policy evaluation to ASP.NET Core's ([startup checks](docs/reference/startup-checks.md)).
