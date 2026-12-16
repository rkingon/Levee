---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` builds the solution less its tests:** its first build leaves out each project whose own file sets
  a test's `LeveeRole`, unconditioned, through a filter of the solution it writes to `.levee/dev-build.slnf`. A
  PipelineTest project so marked that LEVEE127 still holds to an outcome no test asserts no longer keeps a Host from
  starting and saying what it refuses; one whose role is imported or conditioned is built, and still does. `dotnet
  test` and a build of the solution fail on it as before ([developing locally](docs/dev.md#you-write)).
- **The dev UI's view stays the one chosen:** a view left before its answer came (the calls list a launch opens on, say)
  no longer replaces the next one when that answer lands late; its reads are cancelled as the next view starts.
