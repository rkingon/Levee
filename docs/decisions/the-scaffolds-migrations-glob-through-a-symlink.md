---
status: built
release: next
from: a trial
---

# The scaffold's `.editorconfig` section for migrations, built through a symlinked path

Built: Levee's build hands each `.editorconfig` to the compiler relative to the project, as it hands it the sources, so
built through a symlinked path (macOS's `/tmp`) the scaffold's `.editorconfig` applies as it does through the real one, and
a migration `dotnet ef` writes is still generated code. Every app on Levee's packages has it, scaffolded before or after.

**Why:** the glob wasn't the cause. The compiler names its sources from its working directory, which the OS reports by its
real path (`/private/tmp/...`), while MSBuild found the `.editorconfig` through the path the build was given (`/tmp/...`); a
config applies only to sources under its own directory, so the whole file was skipped there, and CA1861 failed a
migration. A path both sides resolve alike fixes every section of every app's config at once, where a glob can't.
