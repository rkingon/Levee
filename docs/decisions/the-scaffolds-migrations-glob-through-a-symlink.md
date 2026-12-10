---
status: held
release: 0.12.1
from: a trial
---

# The scaffold's `.editorconfig` section for migrations, built through a symlinked path

Held for 0.13: the scaffold marks its migrations by `[src/**/Migrations/**.cs]`, which Roslyn matches against the path as the
build is given it; built through a symlink (macOS's `/tmp`), the section doesn't apply and CA1861 fails a migration.

**Why:** the glob is the scaffold's, written into every app; changing it is a change to what `new` writes, tested across its
scaffolds.
