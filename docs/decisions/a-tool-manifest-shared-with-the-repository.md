---
status: built
release: 0.9.0
from: a trial
---

# `levee new --output .` writes a second tool manifest beside the repository's

The app's tools go into the manifest the repository has, at its root (as `dotnet new tool-manifest` writes it on .NET 10) or
in `.config`; one pinning a tool of the app's at another version, or two manifests, are named and refused before anything
is written.

**Why:** two manifests pin the same tool twice, and which one a command reads depends on where it's run from.
