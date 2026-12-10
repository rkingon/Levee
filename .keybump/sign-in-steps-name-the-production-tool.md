---
bump: patch
---

## Docs
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold), step 5:** a production deploy's Tool also makes the
  roles, the queue's tables and the runtime roles' grants, which the scaffold's leaves to `dotnet levee dev`
  ([why](docs/decisions/the-scaffolds-tool-on-levee-identity-in-production.md)).
