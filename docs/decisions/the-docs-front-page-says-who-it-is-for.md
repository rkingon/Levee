---
status: open
release: next
from: the maintainer
---

# The front page says who Levee is for, and shows what it holds

Open, slotted into [0.15.0](../roadmap.md#0150): the README and the site's front page (`site/src/pages/index.astro`)
open on a list of the decisions Levee makes and leave what each one holds for the reader to find in the changelog. They
lead with what Levee is for, reliable agent-driven development within a constrained application architecture (built for
agents, governed by architecture), and the difference that makes: a framework provides capabilities, Levee restricts
which implementations compile; an architecture a framework suggests is a convention, Levee's is a build contract; a
framework's docs guide a developer, Levee's diagnostics prescribe the fix. Then they show what it holds, each with
the guarantee it gives and how it's held (a rule that refuses the wrong shape, or Postgres that refuses the wrong
write): every call one pipeline that authorizes, scopes, audits and commits; a tenant's rows isolated by the database,
tested as the app's own role; an audit written in the write's own transaction; a job enqueued in its caller's
transaction and run through the same pipeline; a vendor send safe to repeat; sign-in, guests and a tenant's own
single sign-on; a module of the app's own composed by one reference; a Host's health and its measures. And they show
each reader their way in: an agent to the brief and `llms.txt`, a person to what Levee holds and what they still
decide ([as positioned](positioning-the-architecture-decided.md)).

**Why:** someone evaluating Levee from its front page today sees a list of mechanisms and decides it's an experiment;
the same person reading the changelog finds transaction isolation, credential consistency, expired job claims and
start-up sequencing held by construction. The front page says what the engine is and what it holds, not only that it
has one.
