---
bump: patch
---

## Levee.EntityFrameworkCore
- **The start's refusal of an aggregate's unheld tables gives one fix for any installation:**
  `migrationBuilder.UpgradeLeveeSchema()` then `migrationBuilder.HoldAggregates<YourDbContext>()` in the owner's migration,
  then the runtime role's grants. It named the upgrade for an installation from before 0.9.0 alone, which a 0.11.0 one
  keeping OAuth grants needs too ([why](docs/decisions/the-trigger-checks-fix-for-an-earlier-installation.md)).
