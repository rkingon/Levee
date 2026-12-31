---
status: declined
release: 0.33.0
from: the maintainer
---

# A mark on an operation that makes an assistant ask its person first

Declined: which tools ask first is `LeveeAssistantOptions.RequiresApproval`, a predicate over the operation's descriptor
(an operation metadata attribute of the app's own read with `d.Get<T>()`, its effects, whether it reads), none by default.
A tool it picks is Microsoft's `ApprovalRequiredAIFunction`, and asking is the app's chat's. `Destructive` keeps its
meaning: refused until a person approves that very call on the platform, whatever the assistant asked.

**Why:** asking is the app's choice, made where it builds its chat, and a mark in Levee's contract would be a rule every
app pays for to serve the ones with an assistant. MCP's `DestructiveHint` is true for every write, so it isn't the same
question either.
