---
status: open
release: next
from: an audit
---

# A scope key compared exactly in every isolation

Open, slotted into [0.15.0](../roadmap.md#0150): a module's Guid-declared table compares its column's text with the scope exactly (0.14.0), but `EnableScopeIsolation(..., "uuid")` casts the scope to `uuid`, and partition and parent policies cast to their configured column type, so on a `uuid` column two spellings of one key reach the same rows; a text column under a case-insensitive or punctuation-blind collation, or an integer owner (`01`, `1`), does the same. On a new or upgraded installation, each policy compares its scope, partition or parent key exactly; a child stays held to its root, the start check refuses a weaker policy, and founding judges a partition by the same key.

**Why:** isolation is Levee's promise by construction; one that holds only while nothing spells a key differently isn't, and an upgrade that changes installed policies is cheaper before 1.0 than after.
