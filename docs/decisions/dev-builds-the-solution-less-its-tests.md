---
status: built
release: 0.17.1
from: a trial
---

# `dotnet levee dev` builds the solution less its tests

Built: `dotnet levee dev`'s first build is a filter of the solution, `.levee/dev-build.slnf`. It lists every entry as
the solution spells it, except each project whose own file sets a test's `LeveeRole` (`UnitTest`, `PipelineTest`,
`BrowserTest`, `TestSupport`) in an unconditioned top-level `PropertyGroup` ([developing locally](../dev.md#you-write)).
A project whose role is imported, conditioned or said beside another is built, as it was; from 0.17.2, so is one MSBuild
evaluates as another role after its imports (a `Directory.Build.targets`, an import after its role), or can't evaluate,
since a test's role read from its file alone can be wrong. LEVEE127 is unchanged, and
`dotnet test` and a build of the solution still fail on an outcome no test asserts.

**Why:** LEVEE127 fails the PipelineTest project's build until each operation and declared code is sent by a test. When
dev built the whole solution first, an app couldn't start a Host, or see what its start refuses, until every test was
written. The rule holds what ships, and the start is where a developer learns what to write next.

**Not taken:** a filter of the Hosts, webs and Tool alone. Dev reads more than they reference: a migrations project
`dotnet ef` runs unbuilt, a Tool whose role is imported. Downgrading LEVEE127 in dev, a property dev would set for
every build, would leave the rule weaker wherever that build's output is used. Building the tests in the background
after the start: nothing reads them until `dotnet test`.
