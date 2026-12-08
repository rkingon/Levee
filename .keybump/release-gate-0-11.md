---
bump: patch
---

## Repository
- **An upgrade from 0.10.0 is tested:** `ReleaseUpgradeTests` brings what v0.10.0's CLI printed (`db schema --jobs`,
  `db grants app --jobs-role jobs`, `db drain drain`) up to this release's installation, and a drain started on it reads
  past a running transaction once upgraded, as the role 0.10.0 granted.
