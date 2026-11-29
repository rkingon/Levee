---
status: built
release: 0.0.1-alpha.3.1
from: a trial
---

# `IAmbientTransaction` internal

`IAmbientTransaction` is internal, Levee's own, so app SQL has one path, the context's `SqlQuery`/`ExecuteSql`, which
LEVEE004 judges.

**Why:** A trial's agent ran its whole data layer as Dapper on the operation's connection: row-level security and the
audit held, the aggregate language and versioning didn't. Only Levee's own packages used it, and public is only what an
app writes against.
