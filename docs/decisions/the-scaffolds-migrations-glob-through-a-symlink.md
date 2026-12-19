---
status: built
release: next
from: a trial
---

# The scaffold's `.editorconfig` section for migrations, built through a symlinked path

Built: Levee's build hands each source to the compiler by its full path, as MSBuild names it, so built through a symlinked
path (macOS's `/tmp`) the scaffold's `.editorconfig` applies as it does through the real one, and a migration `dotnet ef`
writes is still generated code. Every app on Levee's packages has it, scaffolded before or after.

**Why:** the glob wasn't the cause. The compiler resolves a relative source from its working directory, which the OS
reports by its real path (`/private/tmp/...`), while MSBuild named the `.editorconfig` above it by the path the build was
given (`/tmp/...`); a config applies only to sources under its own directory, so the whole file was skipped there, and
CA1861 failed a migration. Sources spelled as MSBuild spells the configs match whatever the path, for every section of
every config, where a glob can't; rewriting the configs' paths instead would misplace one outside the linked tree.
