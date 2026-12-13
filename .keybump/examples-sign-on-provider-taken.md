---
bump: patch
---

## Docs
- **[Its client secret](docs/sign-in.md#its-client-secret):** the example's `sign_on.configure` answers its declared
  `sign_on.provider_taken` where another tenant's provider holds the id, written through `IFlush` so the key judges it
  as the row is written; two first configurings of one id in one tenant are taken in turn. Any other key taken stays
  `conflict`.

## Repository
- **The Examples' MCP test runs on the migrated schema:** `AgentToolsTests` starts from `PipelineFixture`'s migrations
  rather than a copy of their tables.
