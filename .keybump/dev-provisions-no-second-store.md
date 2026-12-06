---
bump: patch
---

## Docs
- **Dev provisions no second store:** `[Cached]` holds without a shared store; an app's own comes up as its compose
  service, its endpoint in the Hosts' `appsettings.Development.json`, then `dotnet levee dev`
  ([caching in development](docs/caching.md#in-development), [declined](docs/decisions/dev-provisions-no-second-store.md)).
