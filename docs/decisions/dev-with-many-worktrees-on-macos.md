---
status: held
release: 0.12.2
from: a consumer
---

# `dotnet levee dev`'s `dotnet watch` failing with many worktrees, on macOS

Held: the SDK's, not Levee's. Set `DOTNET_USE_POLLING_FILE_WATCHER=1` where `dotnet levee dev` runs (the shell, or the
tool that starts it), and stop `dotnet watch` processes left over from earlier runs: each holds its folders' watches
until it exits.

**Why:** measured on macOS with a scaffold and 30 worktrees nested in its repository, then 30 outside it. `dotnet watch`
(SDK 10.0.404) spends a macOS file-system event stream on every folder it watches. About 90% of them are folders holding
an MSBuild import (the SDK's own, each package's `build/`), each watched without its subfolders. A Host takes 63 and a
web 60, so one `dev` takes about 125. Nested worktrees cost nothing: none sits in a folder watched with its subfolders,
and the counts were the same with 0, 10 or 30. The streams are the machine's to share among every process, about a
thousand in all. Several worktrees' `dev`, or watches left running, use them up, and the next watch fails to start one
(`Failed to start the EventStream`). `dotnet watch` then recreates the watcher on that error over and over: it never
builds, warns without end, and its stack only grows. Polling uses no event streams: with it, the Host and the web
watched with none and rebuilt on an edit, at about 2% of a core while idle.

Not taken:
- **Removing the project file's `Watch` item** ([the decision](dev-sees-a-file-in-a-new-folder.md)): it saves streams
  (one tree per project, where the SDK would watch `Health/`, `obj/` and the rest one by one: 8 more per Host
  without it). It also keeps a project-file change heard in a checkout under a hidden folder (`.claude/worktrees`),
  where `dotnet watch` drops a change to any file it didn't list.
- **`dev` setting polling for every app:** it costs threads and CPU on every platform, including Linux, whose
  watcher has no such budget. Which watcher a machine runs is the developer's to choose.
