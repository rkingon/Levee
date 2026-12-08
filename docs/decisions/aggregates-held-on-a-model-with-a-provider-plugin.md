---
status: open
release: next
from: a consumer
---

# `HoldAggregates<TContext>` building a model that needs a provider plugin (pgvector's `UseVector`)

Open, slotted into [0.11.0](../roadmap.md#0110): the model `HoldAggregates` builds is configured with the app's provider
plugins, so a context with a vector column (or any type a plugin maps) holds its aggregates.

**Why:** a consumer's context with a vector column couldn't have its aggregates held: the model `HoldAggregates` builds
didn't take the plugin that maps the column.
