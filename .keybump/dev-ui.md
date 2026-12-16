---
bump: minor
---

## Levee.Cli
- **`dotnet levee dev ui`** opens the collector's page: traces, the inbox (a delivery's HTML in a sandboxed frame, a code
  only when asked for), jobs and a retry (a stuck one rescued, for the attempt shown), the running Host's catalog and its Mermaid diagrams (drawn offline from the
  tool's own copy), a web's sign-in, and a playground that runs an operation on a Host through its own operations'
  route (`/ops`, or the path named beside the Host and kept), as the claims given or a token the Host issued ([the UI](docs/dev.md#ui)).

## Levee.AspNetCore
- **`MapLeveeOperations` proves the Host to dev's playground:** under `dotnet levee dev` alone, its group answers
  the `LEVEE-DEV-HELLO` method at the operations' own path with the run's token, so the collector sends a call only to the
  Host it started; it takes no path of the app's.

## Docs
- **[Developing locally](docs/dev.md#ui):** the UI, what each part reads, and the playground's caller
  ([the decision](docs/decisions/dev-ui-reads-what-the-cli-reads.md)).
