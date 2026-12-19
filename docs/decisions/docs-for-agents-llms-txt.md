---
status: built
release: 0.0.1-alpha.3.1
from: a trial
---

# Docs for agents, generated (`llms.txt`, `llms-full.txt`)

Partly superseded by [The brief is an agent's one read](brief-is-the-agents-one-read.md): `llms-full.txt` is gone, and
an agent in an app reads `dotnet levee brief` and `dotnet levee docs`; what remains is `llms.txt`, generated from the
same sources, indexing the site for an agent outside an app.

The site serves every page and rule as markdown in one fetch, from the same sources, checked on every PR, and the
scaffold's `AGENTS.md` points at it. Each release's copy is kept since alpha.5 ([docs per
version](docs-per-version.md)).

**Why:** One of a trial's agents crawled the site's HTML; the other read Levee's source instead.
