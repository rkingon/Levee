---
status: held
release: 0.9.1
from: the maintainer
---

# A third-party client acting in a partition's sub-scopes (`acme:live`)

Held: a delegate is bound to the partition's own key, compared exactly as an operation's scope key, so a consent in `acme`
reaches none of `acme:live`'s operations, whatever the member may do there. Slotted into [0.10.0](../roadmap.md#0100),
beside the sub-scope binding work, where a credential's reach into its partition's sub-scopes is decided once for keys,
clients and delegates alike.

**Why:** a consent names one place and the words for it. Widening a delegate alone would give a member's consent more reach
than the same member's key, before that reach is designed.
