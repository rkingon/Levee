---
status: built
release: 0.12.2
from: a consumer
---

# A post fragment's `int?` field, left unset whatever the form sent

Built: a post fragment binds a field to a nullable value type's `[Parameter]` (`int?`, `DateOnly?`, `Guid?`) as it binds
its type: sent, it's read as that type; sent empty, it's null; not sent, the parameter is left as it was. A repeated
field's (`IReadOnlyList<int?>`) empty values are null in place. A value that doesn't read is refused by the field's name,
as before. A route still carries no nullable value
([LEVEE035](../rules.md#levee035-htmx-is-wired-by-leveewebs-components-to-typed-fragments)). Fields are found on the
component and its bases.

**Why:** a form sends an empty field for no value, the shape a nullable field means, and no binder was found for
`Nullable<T>`, so the field was dropped and the parameter rendered unset, with nothing said.
