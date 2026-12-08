---
status: built
release: 0.11.0
from: a consumer
---

# `HoldAggregates<TContext>` building a model that needs a provider plugin (pgvector's `UseVector`)

Built in 0.11.0: `HoldAggregates<TContext>` builds the context's model from the design-time factory in the context's
assembly, given no arguments, so the provider is configured as the app configures it, its plugins included. An app with
a vector column and the factory the docs write beside its context writes nothing new: that factory already carries
`UseVector` for `dotnet ef` to write the migration ([migrations](../postgres.md#migrations)). A context with no factory is built on the bare provider as before, and one its
plugin is missing from is refused, naming the factory as the fix.

**Why:** a consumer's context with a vector column couldn't have its aggregates held: `HoldAggregates` built its model on
`UseNpgsql()` alone, with no plugin to map the column. Levee's other reads of the model (the start's checks, the unit of
work) take the context the app registered, plugins included.
