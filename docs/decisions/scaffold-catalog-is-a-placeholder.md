---
status: built
release: 0.0.1-alpha.4.1
from: a trial
---

# The scaffold's catalog, a placeholder until the app writes its own

A catalog exactly as some release's `new` wrote it is recognized as the placeholder it is, and the build's against it is
one change that strands no one; still a change, so `check` fails until it's written, as for any. Once written, it's
published, and judged as every catalog is.

**Why:** `new` writes the scaffold's catalog so a new app is green and held from its first change, but no client or job
was ever built on it: the first catalog written over it reported removing the placeholder refusal
(`access.unconfigured`) as breaking. Writing no catalog until the app's first `--write` was the other shape, and lost
the hold: nothing would tell an agent to write one. Marking the file unpublished would change the format every alpha.4
catalog is in. It's known by its exact text, held for every release's scaffold (`NewApp.Placeholders`, the last the one
`new` writes, proved what the scaffold's build serves), not by its shape: a shape that admits the placeholder admits a
near-copy someone edited, and would be redrawn each time the scaffold changed. The text is matched before it's parsed,
so an app scaffolded by a release whose catalog format has since changed is still known. An app that deployed the
scaffold unchanged and kept its catalog as `new` wrote it isn't held to it; its ping is a placeholder too.
