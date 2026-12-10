---
bump: patch
---

## Levee
- **`dotnet levee dev` serves what `generate` writes into a new folder:** each project with a Levee role watches its whole
  folder under `dotnet watch`, so a file in a folder that wasn't there rebuilds the Host as one in an existing folder does
  ([its decision](docs/decisions/dev-sees-a-file-in-a-new-folder.md)).
