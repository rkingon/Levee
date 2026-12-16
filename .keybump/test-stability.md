---
bump: patch
---

## Repository
- **A library built again keeps its recorded compile whole:** the Docs tests' reach check no longer fails after a second
  build because the incremental clean deleted the generated files the record names, and a build after one went missing
  compiles again (`src/Directory.Build.targets`).
- **Tests that set the process's environment run alone** (CLI suite), and the audit's marked-value check uses values no
  row's key or version can read as. `ScaffoldToolTests` moves from the CLI suite's rest to the pipeline shard.
