---
status: declined
release: 0.10.1
from: a consumer
---

# The catalog generated at build time and checked, rather than committed

Declined: `catalog.json` stays committed beside the Host, and changes made in parallel merge through its driver
([catalog.json merged by entry](catalog-merged-by-entry.md)).

**Why:** the committed file is what `diff` holds the build to, what clients and queued jobs were built against, and
`--write` recording a change in the same pull request is the deliberate act a reviewer sees. Generated at build time,
there's no baseline in the change: `diff` would have to build another commit to know what was published, and a change
that strands a client would never show up as a diff to review.
