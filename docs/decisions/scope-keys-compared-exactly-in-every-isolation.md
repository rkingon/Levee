---
status: open
release: next
from: an audit
---

# A scope key compared exactly in every isolation

Open, slotted into [0.15.0](../roadmap.md#0150): a module's Guid-declared table compares its column's text with the scope exactly (0.14.0), but the isolation
`EnableScopeIsolation(..., "uuid")` installs, and partition and parent isolation, cast the scope to `uuid`, so two
spellings of one key reach the same rows; a string scope column under a case-insensitive or punctuation-blind
collation does the same, and so does an integer owner (`01`, `1`). Every isolation Levee installs compares the scope as
the text Levee set, its start check refuses one that doesn't, and an installation's existing policies are upgraded in a
step that keeps a child's policy equal to its root's. The partition founding probe compares the same way.

**Why:** the dispatcher only sets a scope from a membership whose key matches exactly, so no caller reaches another's
rows today; but isolation is Levee's promise by construction, and one that holds only because nothing else spells a key
differently isn't. An upgrade that changes installed policies is cheaper before 1.0 than after.
