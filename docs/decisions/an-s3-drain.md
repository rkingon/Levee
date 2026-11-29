---
status: open
release: 0.0.1-alpha.5
from: the maintainer
---

# A drain that writes to S3

Open, a package of its own after alpha.5: an object per batch, keyed by `EventBatch.Id`, so a retry overwrites it; nothing
in Levee depends on AWS.

**Why:** The batch's id and the superset a retry sends are the contract an object store's drain needs, and
`JsonLinesEventDrain` is its reference; the package is the vendor's SDK and nothing else.
