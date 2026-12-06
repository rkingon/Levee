---
status: built
release: 0.8.0
from: a trial
---

# `dotnet levee new` refused a repository that only had a README and a nuget.config

Built: `new` writes into a directory in use when nothing in it collides with the app. It writes the app whole somewhere
empty first, then checks every file it would write against the directory: an existing `.gitignore` gains the app's lines
it lacks, an existing `nuget.config` the app's package source beside its own, and a README, `.git` or anything else the
app doesn't write is left alone. A file the app writes that's already there, a file where it needs a directory, or another
solution beside its own is named, every one at once, and nothing is written.

**Why:** a repository is made first (`git init`, a README, a `nuget.config` naming its feeds), and the trial scaffolded
elsewhere and copied it in, dropping its own `nuget.config`'s sources. Refusing only a real collision keeps the promise
that a refused `new` writes nothing.
