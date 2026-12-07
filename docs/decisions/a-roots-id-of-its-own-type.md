---
status: held
release: 0.9.0
from: a trial
---

# A version-held operation can't name a root keyed by a `Guid` that keys others

Kept: `IReadVersionedOperation<TId>` and `IVersionedOperation<TId>` name the root by `TId`'s type, so `TId` keys one root of
the context, and the Host refuses to start otherwise. A root such an operation names is keyed by a typed id of its own, in
Kernel, which an app scaffolded without one adds ([derived values](../derived.md#the-root-it-read-by-its-id)).

**Why:** the commit finds which aggregate to hold by the id's type; a second parameter naming the root would be a second way
to say it, and a typed id keeps one root's id from being passed for another's.
