---
status: built
release: 0.9.1
from: the maintainer
---

# A Host that takes third-party clients and marks no record for their tokens

Built: the Host refuses to start when it takes third-party clients and its own assembly, or the Composition it references,
marks no `[SignedIn(Caller.Delegate)]` record. The refusal's Fix is the record's shape.

**Why:** without the record, a delegate's token makes no caller. A client was listed tools and then refused every call,
which looks like a broken consent rather than a missing line.
