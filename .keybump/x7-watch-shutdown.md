---
bump: patch
---

## Levee.AspNetCore
- **A Host with an open subscription stream stops at once:** `MapLeveeOperations`' streams now end as the Host begins
  stopping, as `LeveeLive`'s do, where they ended only as its signal hub was disposed, after the server's drain had
  waited for them, so an open `watch` held every stop for the whole `ShutdownTimeout` (and a 30-second grace period ended
  in SIGKILL). A stream ended so still sends no `completed`: its client opens it again.

## Docs
- **From 0.17.1 to 0.17.2** ([deploying](docs/deploying.md#from-0171-to-0172)) says a 0.17.2 Host on a schema not yet
  upgraded keeps that release's limit: on 0.17.0's, a long holder's key or once marker still fails (`54000`).
- **A JSON Lines drain's relative directory** ([events](docs/events.md)) lands in the Host's project under
  `dotnet levee dev`, where `dotnet watch` reloads the project for every batch: exclude it, or set `Events:Directory`
  outside it.
