---
status: open
release: next
from: a trial
---

# An operation `generate` writes into a new folder, never served by `dotnet levee dev`

Open, slotted into [0.12.0](../roadmap.md#0120): `dotnet levee dev` rebuilds a Host when a file is added in a new
folder of a project the Host references, as it does for one added in an existing folder.

**Why:** the quickstart's loop is `dev` running and `generate operation` beside it, and a new operation's folders are
new, so the running Host goes on answering `operation.unknown` for it, silently; `dev`'s watches take no key to rebuild
by hand, so the only way out is a restart. A plain `dotnet watch` on the same SDK sees the same file, so the miss is in
how `dev` watches a Levee app; its cause isn't found yet.
