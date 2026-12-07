---
bump: minor
---

## Levee.S3
- **`S3EventDrain(s3, bucket, prefix)`, a new package:** a product-event drain into S3, or a store that speaks its API
  (R2, MinIO, through the client's `ServiceURL` and `ForcePathStyle`): each batch one JSON Lines object at
  `{prefix}{source}/{EventBatch.Id}.jsonl`, its lines as `JsonLinesEventDrain` writes them, so a retry overwrites it, and
  a PUT that fails throws, so the batch is delivered again ([Events](docs/events.md#you-write)).
