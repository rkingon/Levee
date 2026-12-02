---
status: held
release: 0.0.1-alpha.1
from: app-c
---

# `IOptions` and `MemoryCache` in Application

Settings as a record Composition binds; a cache as a port.

**Why:** The core holds no framework. Configuration is wiring; caching is infrastructure behind what the application
needs.

A read's cache is Levee's from 0.0.1-alpha.6.1: [the read declared cached](reads-cached-by-the-dispatcher.md), never a cache
the application holds (LEVEE038).
