---
status: held
release: 0.12.0
from: a consumer
---

# `[Provider(Naming = ...)]` for a vendor whose members are PascalCase

Held: `Naming` is .NET's `JsonKnownNamingPolicy`, which has no PascalCase, and unset it's camelCase. An answer's members
are read whatever their case already, as the web's JSON defaults read; what's sent is named by the policy, so a record the
action sends to such a vendor names each member with `[JsonPropertyName("AccountId")]`.

**Why:** a PascalCase setting means Levee's own enum in place of .NET's on every typed client, or a second setting that
can contradict the first. Neither is worth it for what `[JsonPropertyName]` on the records sent already says, until more
than one consumer's vendors need it.
