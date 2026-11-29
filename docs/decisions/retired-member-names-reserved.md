---
status: built
release: 0.0.1-alpha.5
from: an audit
---

# A retired member's name, reserved (`[Retired]`)

A member removed leaves its name retired on its record, `[Retired("score")]`, as protobuf reserves a field: `diff`
refuses a removal whose name isn't retired, with the retirement as its fix, and a retirement dropped wherever the record
is read across the deploy (a client or caller built before it, a job, a kept answer); LEVEE104 (and the start check)
refuses a member written under a retired name, whatever its case, by its wire name, and a blank one.

**Why:** A result member removed in one release (it had a default) and added again under its name with another type in a
later one passed each adjacent `diff`, but an answer kept before both (a key's replay, a process's recorded step) held
the old shape under the new name: a keyed retry answered `internal`, and a resumed process was stuck until its record
was gone. An extension of LEVEE104, not a rule of its own: it's the contract language's "a record's members are each
written under a name of their own", and LEVEE115 holds a process's input and a step's result to the same walk, as
declared. The record carries its own history: `catalog.json` lists each record's retired names because the build writes
them from the record, so the file stays what the build writes, keeps no tombstone of its own, and a retirement dropped
is a change `diff` sees. It covers every record a contract carries (an input, which a queued job holds; a result; a
stream's item; a nested record; a choice's case), since each is held the same way across a deploy; a choice's cases own
the members, so `[Retired]` on the choice is refused. An input's member removed stays breaking, retired or not: a strict
reader that skipped a retired member would lose a value sent with it unseen, which is why `[JsonIgnore]` is refused.
What a process keeps isn't published, so [its history across releases stays
open](retired-names-in-what-a-process-keeps.md).
