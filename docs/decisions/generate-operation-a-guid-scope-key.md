---
status: held
release: 0.12.0
from: a consumer
---

# A `Guid` scope key from `generate operation`

Held: `--scoped-by Project` and `--parent-by Organization` write the input's key as a `string` (`string Project`,
`string IScopedOperation.ScopeKey => Project;`). An app whose partitions are keyed by a `Guid` changes the property's type
and the key to its text, by hand: `Guid Project`, `string IScopedOperation.ScopeKey => Project.ToString();`
(`IParentScopedOperation.ParentKey` the same), which a `uuid` scope column reads as Postgres writes it.

**Why:** a scope key is text wherever Levee holds it (the transaction's setting, a credential's binding, a claim), so the
input's own type is the app's choice of how it carries one: a `string`, a `Guid`, a typed id in Kernel. A flag would name
one of those and leave the rest to the same edit, and the generated tests and handler read the property the same way
whatever its type.
