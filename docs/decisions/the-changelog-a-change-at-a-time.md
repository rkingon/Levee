---
status: built
release: 0.7.0
from: the maintainer
---

# The changelog written a change at a time, and kept by release

Built: each change leaves its notes in `.keybump/<slug>.md`, in the sections a release reads (`Upgrading`, a package,
`Docs`, `Repository`), and a release merges them into `CHANGELOG.md` with [KeyBump](https://github.com/rkingon/dotnet-keybump).
`CHANGELOG.md` keeps the newest two releases; each older one is `docs/changelog/<version>.md`. CI and a pre-push hook
refuse a change to what ships without its notes, and Publish refuses a tag on any commit but its release's own.

**Why:** every branch edited the changelog's first lines, so two in flight conflicted there, and a release's notes were
written at its end from what was remembered. A change's own file is written with the change, conflicts with nothing,
and is checked where it's made. A reader wants the newest releases, not every alpha above them.
