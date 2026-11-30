---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A published operation's version precondition removed, and the contract diff passing it

The catalog records whether an operation is held to the version its caller saw (`"versioned": true`, written only where
it is), and `dotnet levee diff` (and `check`) refuse its removal as breaking until the change records it: a client built
on the published catalog still sends the version its reader saw, and its stale edit, refused `store.stale` before, would
be applied over the one it never saw. The Fix keeps the operation an `IVersionedOperation<TId>`; an edit not held to one
is an operation of its own, beside it. Becoming versioned is recorded too, and strands no one. A catalog recorded before
alpha.6 says nothing of it, so it reads as unversioned: an app records its catalog again on upgrade, before any other
change, so a removal after is seen.

**Why:** versions stay opt-in ([concurrency, on by default at the aggregate](concurrency-on-by-default-at-the-aggregate.md)),
but once published the precondition is part of the contract: removing the interface left the input's shape as it was, so
the diff saw nothing, and the guarantee a client relied on went without a word.
