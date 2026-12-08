---
bump: major
---

## Upgrading
- **A design-time factory in the context's assembly is made by `HoldAggregates` too**, given no arguments, as each migration
  that calls it runs: one that reads its arguments gets none there, so it configures the provider alone, as the docs' does.

## Levee.EntityFrameworkCore
- **`HoldAggregates<TContext>` builds the model from the context's design-time factory** in its assembly, so a
  column a provider plugin maps (pgvector's `UseVector`) no longer stops the migration that holds the aggregates. A
  context with no factory is built on the bare provider as before; one whose model needs a plugin is refused, naming the
  factory as the fix ([guide](docs/postgres.md#migrations),
  [decision](docs/decisions/aggregates-held-on-a-model-with-a-provider-plugin.md)).
