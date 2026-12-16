---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev`'s build keeps every project its solution builds, of any kind:** a `.sln`'s entry that isn't a
  `.*proj` (a `.build` or `.targets` project) is built with the rest, where it was left out; a solution folder is none
  ([developing locally](docs/dev.md#you-write)).
