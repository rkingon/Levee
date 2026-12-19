---
status: held
release: 0.12.1
from: a trial
---

# Each release's notes read with `dotnet levee docs`

Held: what an upgrade asks of an app is in the tool already. `dotnet levee docs deploying#upgrading` prints the order and
each version's section after it, what the app and its operator do. A release's
whole notes stay in the repository's `CHANGELOG.md`, and the link a page prints from the tool reads the release's own tag,
never `main` ([the docs command](decisions-read-by-the-docs-command.md)), so it names the notes of the version installed.

**Why:** offline, an upgrade needs what the app must do, which deploying.md carries per version; the rest of a release's
notes say what changed, and a second copy of `CHANGELOG.md` in the tool would be one more file kept in step for reading
that a link already gives.
