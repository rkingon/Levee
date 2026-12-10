---
bump: patch
---

## Levee
- **`dotnet levee dev` serves what's written into a new folder:** each project with a Levee role watches its whole folder
  under `dotnet watch`, so a file in a folder that wasn't there rebuilds the Host as one in an existing folder does
  ([its decision](docs/decisions/dev-sees-a-file-in-a-new-folder.md)).

## Levee.Cli
- **`generate` touches a project it wrote into a new folder of,** its time of last write and nothing else, so a running
  watch on Linux, which misses a file written into a folder the instant it's made, evaluates the project again and finds
  it, and an edit of the project file saved meanwhile isn't lost.
