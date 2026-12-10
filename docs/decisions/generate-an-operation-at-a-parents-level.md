---
status: built
release: 0.12.0
from: a consumer
---

# `generate operation` for an operation at a parent's level

Built: `dotnet levee generate operation ... --parent-by Organization` writes an operation at the parent's level, as
`--scoped-by` writes a partition's: `Level = ScopeLevel.Parent`, its input naming the parent (`IParentScopedOperation`,
`ParentKey`), its handler and its tests, the catalog test asserting the level. It's one of the flags that say whose rows
an operation sees, exactly one of them; a subscription at a parent's level is refused before anything is written, as
LEVEE124 would refuse it.

**Why:** an app with organizations above its projects writes these as often as a partition's, and the generator had no
way to say so, leaving the level and the interface to be written by hand after it.
