---
status: built
release: 0.29.0
from: the maintainer
supersedes: staff-through-any-mcp-client
---

# A staff reconnection starting from what was granted last time

Built: connecting the same client to the same resource again, under the same staff grant, the consent page starts from what
the staff member granted it last time (a write among it only if it was one then too: a word that has since become a write is
theirs to tick again) and marks every other word new, unticked. `ConsentWord.Selected` carries it and `ConsentWord.New` marks
the rest, so an app's own consent page gets both. A first connection is unchanged: reads selected, writes never. It's never
another staff member's choice, another client's (by its application at the provider), another resource's or another grant's.
Revoking the connection on Connected apps, or through `IConsents`, forgets it; its expiry or a reconnection replacing it
doesn't. A write is granted only from the page that showed it as one: the form carries what it showed, sealed to that
consent and client, and a write ticked on a page that showed it as a read is refused, the request started again.

**Why:** staff connections are short-lived by design, so staff re-ticked the same boxes at every reconnect. What's remembered
only starts a box ticked on a page the person reads and answers, freshly signed in; it grants nothing.

**Rolling it out:** a revocation a 0.28 Host makes while 0.29 rolls out forgets nothing, and a page a 0.28 Host rendered,
answered by a 0.29 Host, has a write it selected refused (start again); a 0.29 page answered by a 0.28 Host asks a fresh
sign-in. Each holds only while both run.
