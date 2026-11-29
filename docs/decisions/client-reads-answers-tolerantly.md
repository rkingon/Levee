---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# `LeveeClient` reads answers tolerantly

Answers (results, stream items and problems) are read with `LeveeJson.Answers`, which tolerates a member the producer
adds; the dispatcher's read-back of its own result uses it too, as a caller's read. What a caller requires, its
nullability, and a value it must name are still held, so a removed or renamed member, or a new enum value, still fails
and is still breaking.

**Why:** [The contract diff](contract-diff.md) found that adding a member to a result broke every client already
deployed: the client read answers with the strict wire, so an unknown member was `Unavailable`, and retried. The catalog
is a published language, so its reader tolerates what the producer adds while the producer stays strict on what it
accepts. The strictness lived in the options the client read with, so it's changed there, not caught at the failure.
Inputs and jobs' stored inputs stay strict, each read by the platform as it accepts; an answer the platform kept (a
key's replay, a process's recorded step) is read as a caller reads one, so what the catalog calls safe for an answer is
safe for every reader of one.
