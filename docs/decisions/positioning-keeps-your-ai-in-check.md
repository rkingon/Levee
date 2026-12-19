---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# Positioning

Partly superseded by [Positioning: say which decisions are Levee's and which are the
app's](positioning-the-architecture-decided.md): the README and the site no longer open with the tagline alone; what
remains is the one `LeveeTagline` every package's description leads with, whose words [the front page's
decision](the-docs-front-page-says-who-it-is-for.md) changed in 0.15.0.

"The .NET framework that keeps your AI in check": wrong code fails the build with the fix in the error, and what the
build can't see, Postgres refuses. Every package's description leads with it from one property (`LeveeTagline` in
`Directory.Build.props`), so they can't drift. Through alpha.4 the README and the site opened with it alone; alpha.5's
[positioning](positioning-the-architecture-decided.md) puts the architecture decision beside it.

**Why:** That's what Levee does that a framework of conventions doesn't, and it's what an agent writing the code needs:
the build's message is the instruction, and the database is the backstop.
