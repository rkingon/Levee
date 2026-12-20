---
status: built
release: 0.0.1-alpha.5
from: an audit
supersedes: positioning-keeps-your-ai-in-check
---

# Positioning: say which decisions are Levee's and which are the app's

Superseded by [The front page says who Levee is for, and shows what it
holds](the-docs-front-page-says-who-it-is-for.md): since 0.15.0 the README and the front page lead with what Levee is
for, and the tagline no longer leads.

The tagline stays ("The .NET framework that keeps your AI in check"), and beside it, wherever a reader first meets
Levee (the README, the site's hero, the head of every AI download), the architecture decision it stands for: Levee makes
the architecture decisions and holds them in the build and the database, and each choice that's legitimately the app's
(who may do what, who the caller is, which adapter serves a port, its public API) is one hook.

**Why:** The tagline alone said what Levee guards against, not what it is. A reader deciding whether to adopt it, and an
agent deciding where its code goes, both need the split: what's settled, and where the app decides.
