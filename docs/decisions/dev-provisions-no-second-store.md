---
status: declined
release: 0.8.0
from: a consumer
---

# `dotnet levee dev` provisioning a cache store beside the database

Declined: dev provisions Postgres alone. A cache has no setup of Levee's, and `[Cached]` holds without a shared store,
each process keeping its own results, with fewer hits. An app's own store comes up in the guide's order: its compose
service, its endpoint in the Hosts' `appsettings.Development.json`, then `dotnet levee dev`
([caching in development](../caching.md#in-development)).

**Why:** the database is Levee's to set up because its roles, policies and grants are; a cache store holds nothing of
Levee's that needs setting up, and which store, which image and which settings are the app's.
