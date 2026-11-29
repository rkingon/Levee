---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# Positioning

"The .NET framework that keeps your AI in check": wrong code fails the build with the fix in the error, and what the
build can't see, Postgres refuses. Every package's description leads with it from one property (`LeveeTagline` in
`Directory.Build.props`), so they can't drift. Through alpha.4 the README and the site opened with it alone; alpha.5's
[positioning](positioning-the-architecture-decided.md) puts the architecture decision beside it.

**Why:** That's what Levee does that a framework of conventions doesn't, and it's what an agent writing the code needs:
the build's message is the instruction, and the database is the backstop.
