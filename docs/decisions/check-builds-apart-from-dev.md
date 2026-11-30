---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# `dotnet levee check` hit a static web assets file lock while `dotnet levee dev` ran

Built: `check` builds into `bin/levee-check` and `obj/levee-check` (`BaseOutputPath`, `BaseIntermediateOutputPath`,
restored there too), so it runs beside `dev`'s watches, which build the same projects into `bin` and `obj`. It reads its
catalogs from its own outputs, and keeps the usual `bin` and `obj` out of a project's items, which the SDK does only for
the base paths it's given.

**Why:** two builds of one project into one `obj` race on its files, whichever command started second. Saying "stop dev
first" would make the one gate an app runs wait on the loop a developer works in; a configuration of check's own was
the other way apart, but a solution build refuses a configuration it doesn't declare, and `#if DEBUG` would read
differently.
