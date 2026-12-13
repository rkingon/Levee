---
status: built
release: next
from: the maintainer
supersedes: positioning-the-architecture-decided
---

# The front page says who Levee is for, and shows what it holds

The README and the site's front page lead with what Levee is for: built for agents, governed by architecture, a .NET
framework for reliable agent-driven development within a constrained application architecture, which makes the
architecture decisions, holds them in the build and the database, and leaves each choice that's the app's own to one
hook. Then the difference that makes, in three rows: a framework provides capabilities, Levee restricts which
implementations compile; a framework suggests an architecture, a convention, Levee makes its architecture a build
contract; a framework's docs guide a developer, Levee's diagnostics prescribe the fix. Then what it holds, each
guarantee with how it's held and linked to what holds it (its rules, the start's or the send's checks, its guide's "What
holds it") and to the tests that prove it: every call one pipeline that authorizes, scopes, audits and commits; a
tenant's rows isolated by the database, proved as the app's own role; an audit written in the write's own transaction;
a job enqueued in its caller's transaction and run through the same pipeline; a vendor send safe to repeat; sign-in,
guests and a tenant's own single sign-on; a module of the app's own composed by one reference; a Host's health and its
measures. Then each reader's way in: an agent to `dotnet levee brief`'s index, `brief --need <name>` for a need's every
shape, and `llms.txt` outside an app; a person to what Levee holds and the hooks where they decide.

The README holds it once, between `<!-- front -->` markers; the site renders that block on its front page, relinked to
its own pages, so the two can't say it differently, and `npm test` fails a guarantee that links no rule, check or guide
section, or no test. The package's README links each rule's own page, and its tests and `llms.txt` at the release it
ships.

**Why:** someone evaluating Levee from its front page saw a list of mechanisms and decided it was an experiment; the
same person reading the changelog found transaction isolation, credential consistency, expired job claims and start-up
sequencing held by construction. The front page says what the engine is and what it holds, not only that it has one.
The tagline ("keeps your AI in check") no longer leads the README or the front page; the split it stood beside, what's
Levee's and what's the app's, stays on both.
