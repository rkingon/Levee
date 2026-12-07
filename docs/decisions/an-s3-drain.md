---
status: open
release: 0.8.0
from: the maintainer
---

# A drain that writes to S3

Slotted into 0.9.0, a package of its own: an object per batch, keyed by `EventBatch.Id`, so a retry overwrites it; nothing
in Levee depends on AWS. Until it ships, an object store's drain is the app's one method ([Events](../events.md)).

**Why:** The batch's id and the superset a retry sends are the contract an object store's drain needs, and
`JsonLinesEventDrain` is its reference; the package is the vendor's SDK and nothing else.
