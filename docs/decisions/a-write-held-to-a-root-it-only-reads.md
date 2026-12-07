---
status: built
release: 0.0.1-alpha.6.8
from: a consumer
---

# A recompute that mustn't land over a newer one (a value derived from an aggregate, written by a job)

Built: `IReadVersionedOperation<TId>`. An operation names the root it read (`ReadRootId`) and the version it read it at
(`ReadVersion`, the root's `xmin`, as its view carries it). The root loaded at another version refuses the call
`store.stale` before its handler goes on; as the call commits, after its last save and before its audit, Levee locks
the root `for share` and compares its `xmin` again: moved, gone, or not the operation's scope's, the call is
`store.stale`, not transient, and nothing it wrote commits. A job holding a stale read is cancelled, or ends with its
discard. It declares a write (LEVEE114); its id keys one root, checked at start; and one operation may also be an
`IVersionedOperation<TId>` of another root.

**Why:** a value derived from an aggregate (a campaign's projection, a team's roster) is computed from one version of it,
sometimes slowly, by a job each change enqueues. Two such jobs run at once, and the one that started from the older
version can commit last. Nothing held it: a versioned edit holds the root it writes, and a recompute writes another
table, so nothing locked or compared the root at its save. What an app writes by hand, a check of the version just
before its commit, races the very write it means to catch; Levee closes the race with the lock it compares under,
held to the commit. A write of the root it read is refused, since it moves the version it's held to: an operation that
changes the root is an edit.

The version is the root's `xmin`, not one the app declares: Levee keeps one version per aggregate, which every write of
it moves, and a second one is a column every write would have to remember. An app whose value depends on only some of
the root's members keeps its own fingerprint of them and decides what a stale refusal means: a recompute refused
`store.stale` reads the root again and, if the inputs it depends on haven't changed, publishes again at the new version.

The catalog doesn't record it, as it does a versioned edit: the version is one its sender read itself, usually the
platform's own job, not one a client was shown. Dropping the hold strands no client (it sends the same input, and the
write lands unheld, a regression of the app's own); adding it adds `store.stale`, which a client already reads by its
kind, as it may meet it on any write.
