---
status: built
release: 0.20.0
from: a trial
---

# The scaffold's `.editorconfig` section for migrations, built through a symlinked path

Built: where a build finds an `.editorconfig` through a symlinked path (macOS's `/tmp`), Levee's build hands it to the
compiler by its real path too, so the scaffold's `.editorconfig` applies as it does through the real path, and a migration
`dotnet ef` writes is still generated code. Every app on Levee's packages has it, scaffolded before or after; a build
through no symlink is unchanged.

**Why:** the glob wasn't the cause. The compiler resolves a relative source from its working directory, which the OS
reports by its real path (`/private/tmp/...`), while MSBuild named the `.editorconfig` above it by the path the build was
given (`/tmp/...`); a config applies only to sources under its own directory, so the whole file was skipped there, and
CA1861 failed a migration. Each config under both spellings matches its sources however each was given (a relative one
resolved by the compiler, one an app names by the symlinked path), for every section of every config, where a glob can't;
the sources and every other path stay as the build gave them.
