---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The twelfth independent audit's findings

Redaction walks the contract the serializer wrote (an interface's members, under its names, and either side's marks);
LEVEE104's subscription secret check follows what the serializer writes (interface marks, included fields, ignored
members left out); the dispatcher reads a principal's scope once per call, and a stream's opening scope and a job's
authorized scope are pinned for its rechecks and its run; MCP calls every write possibly destructive; the host's
identity lookup failing is a problem.

**Why:** The same stance as [the second audit's](audit-2-runtime-guard-and-database-stamped-audit.md): each claim a
probe could still falsify is held now, by a test that fires and one that doesn't, or restated as exactly as strong as
the code.
