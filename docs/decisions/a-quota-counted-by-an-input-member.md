---
status: held
release: 0.9.0
from: the maintainer
---

# A quota counted by an input's member (sign-ups per address)

Held: `[Quota]` counts by the caller's subject or the operation's scope
([a quota declared on its operation](a-quota-declared-on-its-operation.md)). One sign-up per address is a unique row of
the app's, which the handler's write meets, or an admission's refusal of what such rows say. Slotted into
[0.10.0](../roadmap.md#0100): a quota counted by a member of the input, kept under a keyed digest of its value.

**Why:** the input is the caller's to choose, so a count by it is a count by what the caller says, and counted by the
value itself, the quota's key would keep a person's data in the clear. A keyed digest answers the second; the first stays
the quota's to say: it limits what's asked for, not who asks.
