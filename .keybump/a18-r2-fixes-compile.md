---
bump: patch
---

## Levee
- **Every Fix and Shape's code compiles as written:** where a message told the app to declare staff or its roles with
  `AddLevee(o => ...)`, which takes the catalog the generated registration passes, it now writes the registration the app
  calls, `services.AddLeveeOperations(configuration, o => o.Staff())` (and `o.Membership(...)`); the credential leads'
  owner step names `LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads)` where it wrote `(...)`; a drain's role is made
  with `LeveeSchema.Roles(<yourAppRole>, <yourJobsRole>, "<drain>")` where it wrote `...`; and a webhook's Shape names the
  app's source, `o.Webhook<<YourSource>>(...)`, where it wrote `TSource`. A test compiles every `AddLeveeHost`,
  `MapLeveeHost`, `AddLeveeOperations`, `AddLevee`, `LeveeSchema.*` and `LeveePostgresOptions` a Fix or Shape writes
  against Levee's real types and generated Host composition.
