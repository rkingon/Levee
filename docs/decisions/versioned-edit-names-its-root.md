---
status: built
release: 0.0.1-alpha.3.1
from: a trial
---

# A versioned edit names its root, refused as it loads

`IVersionedOperation<TId>` names the root (`RootId`), and the unit of work refuses `store.stale` as that root loads,
holding no root the edit only reads. `TId` must key one root type alone or start refuses it (fix: a typed id in Kernel).
A stale edit that would write nothing is refused too: the version is the command's precondition, not a property of its
write.

**Why:** In the alpha.3 trial, both agents loaded the root, compared its version by hand and refused the edit
themselves, because a vendor call before the write ran on a version the caller never saw. A command targets one
aggregate by its identity, a value object in the shared kernel; matching a raw value across root types would be
inference, the line taken when the change-tracker walk came out. In the alpha.3.1 trial, neither agent checked a version
by hand. It's held from after its admissions and its key's claim, since a key's retry answers what the first did, whose
own write moved the version. The root's version, however it was seen (materialized, tracked or not; attached by hand;
already tracked), is its caller's or the call is stale: one rule with two sources, the reads and the tracker, held from
the claim to the commit, since a check on one source alone let the other through each time. The tracker is heard, not
sampled: its `Tracked` and `StateChanged` events, subscribed for the unit alone, keep each instance of the named root it
takes with the version it last held, so a root cleared or detached before the claim is still judged.
