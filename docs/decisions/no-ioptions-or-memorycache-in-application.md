---
status: held
release: 0.0.1-alpha.1
from: app-c
---

# `IOptions` and `MemoryCache` in Application

Held: a setting is a `[Settings]` record the app's composition binds, taken by constructor
([LEVEE120](../rules.md#levee120-settings-are-a-record-the-apps-composition-binds)), never `IOptions` or a key read by
name ([LEVEE039](../rules.md#levee039-a-setting-is-read-from-its-record-never-by-name)). A read's cache is the
dispatcher's, `[Cached(Seconds = n)]` on its operation ([the read declared cached](reads-cached-by-the-dispatcher.md)),
never an `IMemoryCache` a handler or an adapter keeps ([LEVEE038](../rules.md#levee038-a-read-is-cached-by-the-dispatcher)).

**Why:** The core holds no framework. Configuration is wiring, checked whole as the Host starts; a cache keyed by a
string answers one tenant's read to the next caller whose code makes the same string, and outlives the write that
changed what it holds.
