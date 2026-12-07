---
bump: minor
---

## Levee.Cli
- **`dotnet levee generate adapter --acts idempotently|bykey|once`:** an adapter whose actions act at the vendor, each
  port method an action of that kind, its test sending it inside `AdapterOperation.Enter()`. `bykey` and `once` key each
  on the send id the port's method marks `[SendId]`, passed on as handed (LEVEE130), and refuse a method that marks none;
  `once` writes its landed read too, and its test keeps the markers with `AddLeveeOnceRecorder()` and answers each status
  that read takes. `--billed` writes any kind billed ([guide](docs/providers.md#scaffolding-an-adapter),
  [decision](docs/decisions/scaffolding-adapters-whose-actions-act.md)).
