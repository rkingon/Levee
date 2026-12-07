---
status: held
release: 0.10.0
from: a consumer
---

# A version-held root named by its entity type, where three kinds of connection share one id

Held: [a root keyed by an id of its own type](a-roots-id-of-its-own-type.md) stands. A version-held operation finds the
root to hold by `TId`'s type, so three kinds of connection keyed by one `ConnectionId` can't be held, by a catalog's apply
or anything else, and the Host refuses to start. Each kind is a root keyed by a typed id of its own, in Kernel, and the
operation that holds one names that kind's id.

**Why:** naming the root by its entity type beside its id would be a second way to say what the id's type says, and one
id shared by three kinds lets one kind's id be passed where another's is meant, which a typed id per kind refuses at the
build.
