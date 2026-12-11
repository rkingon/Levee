---
status: open
release: next
from: a consumer
---

# A read on one snapshot, and a live stream that outlasts a stale read

Open, for [0.13.0](../roadmap.md#0130) if there's room, else the release after: a read still run at read committed sees one
snapshot across its queries, as several scoped reads already do (repeatable read), so a root and its rows read in two
statements agree; and a live stream's render refused `store.stale` is taken as transient, so the
stream renders again rather than ending for good.

**Why:** a read across two statements can see a write commit between them and be refused `store.stale`, which a live
stream takes as final: one write landing mid-render ends a page's updates until it's reloaded.
