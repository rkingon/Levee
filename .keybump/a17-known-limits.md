---
bump: patch
---

## Levee.Plans
- **The guide says what a partition on a plan no `[Plan]` declares fails:** what reads its plan (`IPlans`' plan and flag
  reads, a gate, a quota by scope, a listing). Its settings, and an operation reading none of these, still run.

## Levee.Analyzers
- **LEVEE250 reads a query builder's value as the app's:** `QueryHelpers.AddQueryString("/docs", "q", "code_challenge")`
  builds, as a search for the term; the term as a query's name, or in a URL's text, is still refused.

## Docs
- **Known limits:** a holder's length in the ledgers' keys ([Operations](docs/operations.md#known-limits)).
