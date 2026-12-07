---
bump: patch
---

## Repository
- **A release publishes when it merges:** Publish runs KeyBump's actions on every push to main and publishes each
  release `CHANGELOG.md` has that no tag does, then tags it and makes its GitHub release; it no longer waits for a tag
  pushed by hand. See [RELEASING.md](RELEASING.md).
