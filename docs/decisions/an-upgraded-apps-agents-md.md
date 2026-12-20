---
status: built
release: 0.20.0
from: a trial
---

# An upgraded app's `AGENTS.md`, as the version it moved to writes it

Built: `dotnet levee new` writes nothing into an app's `AGENTS.md` that an upgrade makes stale: no version, and none of the
brief's own text. It sends an agent to `dotnet levee brief`, which the pinned tool prints, so what it reads is always the
Levee the app builds with, and keeps what's the app's own (its policy, its catalog, its tests, its webs).

**Why:** the file is the app's once written, so an upgrade never rewrites it, and a marked block a command rewrites would
be a second copy of the brief to keep in step. What goes stale is what was copied; pointing at the pinned tool instead
leaves nothing to rewrite. An app scaffolded before 0.20 still names its version there until it edits the file.
