---
status: built
release: 0.13.0
from: a consumer
---

# One fill per kept read

Built, in a process: concurrent misses of a `[Cached]` read under one key wait on one run of its handler. Each caller's
policy, admissions and quota run as before, and its quota is counted once whatever follows. The first to miss runs the
read; the rest let go of their transaction and connection before they wait, then are answered what it kept, through a
hit's own path (typed or the wire, each told the billed sends it saved). A fill that keeps nothing (its handler refused,
failed or was cancelled, it read beyond its partition, it carried a secret) is never handed on: each waiter runs the read
itself, its scope, policy, unit, generation and admissions checked again, refused where its caller has moved or its
database is another than its count's, and counted no more. The waiter's own cancellation ends its wait alone. A caller
inside another call (a handler's send, an admission's, what's detached from a fill) never waits, since it holds what it's
in, and nothing under a fill can wait on it; nor does a read counted under its parent's quota, whose count is the parent
its own transaction pins. A caller arriving after a fill kept its result asks the store, as any later caller does.
Across replicas each process may fill once: [held](one-fill-across-replicas.md).

**Why:** each miss ran the handler, so a read popular the moment its result expired ran once per caller, and a billed
vendor lookup behind it was billed once per caller. A hit already answers what the policy and admissions allow; a waiter
is answered exactly what a hit right after would be, so nothing a caller couldn't read is shared.

Not taken: HybridCache's own stampede protection. It runs one caller's factory and hands every concurrent caller what it
returns or throws, so a waiter would inherit another caller's failure or cancellation, and wait inside its own
transaction, holding its connection. Levee runs the read itself and asks the cache only to store.
