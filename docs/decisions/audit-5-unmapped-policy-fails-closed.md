---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The fifth independent audit's findings

A table the context maps without a policy fails before the first operation (`Shared` for tables every scope reads); the
second-context check reads implementations and runs the guard checks at start; shared bases with any override are
LEVEE016; EF's accessor LEVEE018; policy, admission and input-validation bugs answered as failures; outcomes bounded in
time and told even when the input can't be serialized; `[Secret]` refused in a subscription's input.

**Why:** The same stance as [the second audit's](audit-2-runtime-guard-and-database-stamped-audit.md): each claim a
probe could still falsify is held now, by a test that fires and one that doesn't, or restated as exactly as strong as
the code. A forgotten policy now fails closed.
