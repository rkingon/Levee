---
status: built
release: 0.0.1-alpha.5
from: a trial
---

# The brief indexes every need first

The brief opens with one line per need saying what to write (`[ProviderAction("name", Acts.ByKey)]`, not
`[ProviderAction]` twice), from an `Index` on the same `[Brief]` as the entry, defaulting to the type's name where the
name is what's written. Every index row is within the brief's first 100 lines, and a test fails before that changes.
Since 0.15.0 the index is the brief's whole first read, each entry fetched by the command its row ends with, so it has
no line ceiling ([the brief grows without a ceiling](the-brief-grows-without-a-ceiling.md)).

**Why:** Both of a trial's agents read [`dotnet levee brief`](agent-brief-generated.md) through `head` (`-100`, `-110`),
and the needs are sorted, so who may do what, work after a commit and work that runs for minutes went unread.
