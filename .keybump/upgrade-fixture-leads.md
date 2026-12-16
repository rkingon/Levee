---
bump: patch
---

## Levee.EntityFrameworkCore
- **A pipeline fixture from before 0.15.0 is told to write the credential leads:** the Host's refusal where its leads
  aren't the database's names the fixture's write, `LeveePostgresOptions.Sql = LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads, "<schema>")`,
  beside the Tool's and a migration's; [From 0.14 to 0.15](docs/deploying.md) says it too.

## Docs
- **The sub-folder nginx config forwards the port:** `X-Forwarded-Host $http_host`, since `$host` drops a non-default one.
