---
status: open
release: next
from: a consumer
---

# `LeveePostgres` using the app's development image and server settings

Open, slotted into [0.11.0](../roadmap.md#0110): `LeveePostgres` runs `<LeveeDevPostgresImage>` and its server settings
(`max_connections`), so an app's tests run on the database its development does.

**Why:** 0.10 made development's image the app's choice; tests still ran Levee's, so an extension the app's image
carries (pgvector) wasn't there in tests.
