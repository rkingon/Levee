---
status: built
release: 0.9.0
from: the maintainer
---

# A drain that writes to S3

`Levee.S3`, a package of its own: `S3EventDrain(s3, bucket, prefix)` writes each batch as one JSON Lines object at
`{prefix}{source}/{EventBatch.Id}.jsonl`, its lines as `JsonLinesEventDrain` writes them, so a retry overwrites it; a PUT
that fails throws, so the batch is delivered again. A store that speaks S3's API (R2, MinIO) is reached through the
client's `ServiceURL` and `ForcePathStyle` ([Events](../events.md)). Nothing else in Levee depends on AWS.

**Why:** The batch's id and the superset a retry sends are the contract an object store's drain needs, and
`JsonLinesEventDrain` is its reference; the package is the vendor's SDK and nothing else.
