---
status: held
release: 0.12.1
from: a trial
---

# Each release's notes read with `dotnet levee docs`

Held for 0.13: an upgrade's second step is a release's **Upgrading** notes, which are in the repository's `CHANGELOG.md`,
not in the tool. The link a page prints from the tool reads the release's own tag, never `main`
([the docs command](decisions-read-by-the-docs-command.md)), so it names the notes of the version installed.

**Why:** a page the tool serves is a new one, with links of its own to the decisions and pages it names; a fix release ships
no new page.
