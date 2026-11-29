---
status: built
release: 0.0.1-alpha.5
from: the maintainer
---

# An app in one line (`dnx levee.cli --prerelease new Acme.Billing`)

`dotnet levee new`, run without installing it (`dnx`, the .NET 10 SDK's `dotnet tool exec`), writes the app, pins its
tool manifest and packages to the version that ran, restores and builds it. What the app is made of beyond a project per
role is a flag each (`--surface http|mcp|both`, `--no-jobs`, `--composition`, `--tool`), asked on a terminal and
nowhere else.

**Why:** Every app starts the same way, and five lines (a manifest, an install, `new`, `cd`, a restore and build) were
five places for an agent to slip. Pinning the version that ran, whether it ran pinned to a release or the newest,
makes the app's `dotnet levee` the tool that wrote it, so its brief is its own version's. The build runs with no build
server or reused node, so nothing it starts holds a caller's output open (an agent's shell, CI). The questions are plain
lines read and written, not a prompt library: eight questions don't need one, and a package in the tool is one more
thing to pin. Each names its flag and the last prints the command that says it all, so a person learns the flags an
agent passes; nothing is asked without a terminal or with `--defaults`. The flags are `--ask` and `--defaults`, not
`--interactive` and `--yes`: `dotnet tool exec` takes both as its own (`--yes` silently, as the download's
confirmation), so through `dnx` neither reached `new`. The docs lead with
`--prerelease` until Levee's first stable release, then drop it.
