---
bump: patch
---

## Levee.Plans
- **The guide says what a partition on a plan no `[Plan]` declares fails:** what reads its plan (`IPlans`' plan and flag
  reads, a gate, a quota by scope, a listing holding a gated operation). Its settings, and an operation reading none of these, still run.

## Levee.Analyzers
- **LEVEE250 reads a query builder's values as the app's:** a value handed to `AddQueryString`, `QueryString.Create`,
  `QueryBuilder` or a `KeyValuePair` is encoded, so `AddQueryString("/docs", "q", "code_challenge=example")` builds, as a
  search for the term; the term as a query's name, or in the URL a builder starts from, is still refused.

## Docs
- **Known limits:** a holder's length in the ledgers' keys ([Operations](docs/operations.md#known-limits)).
