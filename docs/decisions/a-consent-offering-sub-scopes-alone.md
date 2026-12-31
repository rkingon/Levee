---
status: built
release: 0.33.1
from: a consumer
---

# A consent offering a partition's sub-scopes and never the partition

Built: `t.SubscopesOnly("live", "test")`, in place of `t.Subscopes("live", "test")`, offers `acme:live` and `acme:test` on the
consent page and never `acme`. Off by default. An answer naming the partition is refused as an unoffered sub-scope is. The
offer is kept with each request as it's asked, as `Subscopes`' is. A client connected at the partition before keeps that
connection until it's revoked, and is asked for no further words there, since no consent could give them.

**Why:** the consumer's app runs every operation in a mode, so a client connected at the bare partition is refused everything:
the page offered, and had chosen, a connection that does nothing. Other apps do run work at the partition itself, so what's
offered is the app's choice.

**Rolling it out:** every Host serving sign-in on 0.33.1 first. An earlier one offers the partition, and takes an answer naming it.

Not taken:
- **A second setting beside `Subscopes`:** set without any names it would offer nothing.
- **Never offering the partition where sub-scopes are named:** an app with work at both would lose one.
