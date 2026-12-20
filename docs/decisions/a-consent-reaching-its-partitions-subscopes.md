---
status: held
release: 0.20.0
from: the maintainer
---

# A consent in a partition reaching its sub-scopes (`acme` acting in `acme:live`)

Held: a delegate is bound to the one key its member chose, compared exactly; a consent in `acme` reaches none of
`acme:live`'s operations. A member who wants a client to act at a sub-scope consents at that key, where the app offers it
([`t.Subscopes(...)`](a-delegate-in-a-sub-scope.md)).

**Why:** a key and a registered client are bound to one scope key, compared exactly. Widening a delegate alone would give
a member's consent more reach than the same member's key, before a credential's reach into its partition's sub-scopes is
decided once for all three.
