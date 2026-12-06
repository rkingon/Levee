---
status: built
release: 0.8.0
from: a trial
---

# `dotnet levee dev` and `diff` took a Host from a copy of the docs inside the repository for the app's

Built: the app is its solution. Every command that looks for the app's projects (`dev`, `diff`, `catalog`, `check`,
each `generate`) finds the nearest solution at or above where it runs, its `.slnx` (else its `.sln`; two of a kind are
refused, naming them), and reads the app's projects from what it lists, by their `LeveeRole`. A project it doesn't list
(a vendored sample, a copy of the docs' examples, a `tools/` Host, a submodule) is no part of the app wherever it sits:
`dev` never runs it or reads its migrations, and `diff` never counts it as a second Host. A project named on the
command line (`dotnet levee diff <its .csproj>`) is still read as named.

**Why:** each command walked the directory tree, so one repository holding another Levee project beside the app (the
trial's copy of these docs) ran that project's Tool as the owner, and refused `diff` for "2 Host projects". The solution
`new` writes is already what `check` and the build read; making it every command's answer leaves one definition of the
app, and it's one the developer already keeps.
