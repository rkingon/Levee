---
status: declined
release: 0.0.1-alpha.5
from: the maintainer
---

# A drain per vendor (Segment, PostHog, Inngest) in Levee

Not Levee's: an app runs one drain to its own store, and what fans events out to vendors runs outside the app, reading
that store.

**Why:** A vendor's drain would put the vendor's API, its retries and its quirks into every app's process, and a second
destination would be a second thing each release ships. One drain per store keeps the app's guarantee (at least once,
keyed by batch) where it's held; who downstream reads it is downstream's.
