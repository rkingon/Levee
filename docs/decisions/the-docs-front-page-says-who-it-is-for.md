---
status: built
release: 0.15.0
from: the maintainer
supersedes: positioning-the-architecture-decided
---

# The front page says who Levee is for, and shows what it holds

The [README](../../README.md) and the site's front page lead with what Levee is for (built for agents, governed by
architecture), then how that differs from a framework, then what it holds: each guarantee with how it's held, linked to
the rules, checks and tests that hold it, then each reader's way in, an agent's brief and `llms.txt`, a person's hooks.
The README holds that block once, between `<!-- front -->` markers, and the site renders it, so the two can't say it
differently; `npm test` fails a guarantee that links no rule, check or guide section, or no test that exists.

**Why:** someone evaluating Levee from its front page saw a list of mechanisms and decided it was an experiment; the
same person reading the changelog found transaction isolation, credential consistency, expired job claims and start-up
sequencing held by construction. The front page says what the engine is and what it holds, not only that it has one.
The tagline ("keeps your AI in check") no longer leads the README or the front page; the split it stood beside, what's
Levee's and what's the app's, stays on both.
