---
status: built
release: 0.12.1
from: a trial
---

# A member a webhook's payload may leave out, read as null

Built as the page and a test: a source's record says a member may be absent with a default (`string? Phone = null`), and
a payload that leaves out a member with none is rejected `inbound.unreadable` (`it lacks phone`), answered 2xx as every
kept delivery is. [Answered once it's kept](../inbound.md#answered-once-its-kept) says so, and
[Testing it](../inbound.md#testing-it) has a test assert how a delivery ended, never the 2xx alone. The reader is unchanged:
a nullable member a payload leaves out isn't read as null.

**Why:** nullable and optional are two facts, and the record already says each: `string?` that a value may be null, a
default that the member may be absent. Reading an absent nullable as null would take a payload missing a member the vendor
always sends as one that sent null, the drift a rejection exists to show.
