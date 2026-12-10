---
status: built
release: 0.12.0
from: a trial
---

# An operation `generate` writes into a new folder, never served by `dotnet levee dev`

Built: every project with a Levee role adds its own project file as a `Watch` item when `dotnet watch` evaluates it
(`Levee.targets`, `DotNetWatchBuild`), so the watch follows its whole folder. On Linux a new folder is watched only once
its own event is handled, so a file written into it at once, as `generate` writes one, is missed still: `generate`
touches each project it wrote into a new folder of (its time of last write, never its contents, which an editor may be
saving), and the watch, which always sees a project file change, evaluates the project again and finds it. The Host is rebuilt and restarted, and its operation served.
`ScaffoldDevTests` generates one into new folders while `dev` runs and waits for the Host to serve its handler.

**Why:** `dotnet watch` watches, as a tree, only the folders that hold a project's `Compile`, `AdditionalFiles` and `Watch`
items, never its project file's own. A scaffold's Contracts and Application hold every file in a folder (`Health/`), so a
folder added beside it was never watched, and the running Host answered `operation.unknown` with nothing said. A plain
`dotnet watch` misses it the same way on a project with no file at its root; the trial's comparison had one.
