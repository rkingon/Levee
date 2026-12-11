---
status: held
release: 0.13.0
from: a consumer
---

# One fill per kept read across replicas

Held: concurrent misses of a `[Cached]` read in different processes each run its handler, so each replica a burst
reaches fills it once where every caller used to. One fill per process is [built](one-fill-per-kept-read.md), with the
callers it leaves to run the read themselves.

**Why:** coordinating before the send needs a claim on the key every replica sees, held while the fill runs, and a rule
for a claim that lapses. Levee has neither: the shared store is optional (`IDistributedCache`, which a single process
runs without), a result holding personal data never reaches it, and keeping can fail. A claim in the database would
outlive no crash honestly: a replica can die after the vendor received the request, and the claim's lease lapsing then
lets a second send through, which is the charge it was for. Levee's `Acts.Once` marker tells a claim abandoned before the
wire from one handed to it, at the cost of a read that finds what landed; a read's fill has nothing to find. That's a
design of its own, for an app that shows the in-process fill isn't enough.
