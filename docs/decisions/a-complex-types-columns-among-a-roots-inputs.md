---
status: held
release: 0.12.2
from: a consumer
---

# A complex type's columns named among a root's inputs (`HasInputs`)

Held: `HasInputs` names the root's own members and its child rows, not a complex type's columns; a value that reads one
keeps `ReadVersion` alone ([Derived values](../derived.md)), refused on any change of the root. Reopened once a second
app needs it.

**Why:** one app has asked, and the root's version already holds the value, if more often than it needs.
