---
bump: patch
---

## Levee.AspNetCore
- **A Host with an open subscription stream stops at once:** `MapLeveeOperations`' streams now end as the Host begins
  stopping, as `LeveeLive`'s do, where they ended only as its signal hub was disposed, after the server's drain had
  waited for them, so an open `watch` held every stop for the whole `ShutdownTimeout` (and a 30-second grace period ended
  in SIGKILL). A recheck under way ends with it, and a stream still opening is answered `503` (`operation.cancelled`).
  A stream ended so sends no `completed`: a live page's browser opens it again and is brought up to date, as after any
  break; a `LeveeClient` enumeration ends as it does on `completed`, so a reader of its own opens it again to go on
  following, and reads what is from its opening items (there is no cursor to resume from).

## Docs
- **From 0.17.1 to 0.17.2** ([deploying](docs/deploying.md#from-0171-to-0172)) says a 0.17.2 Host on a schema not yet
  upgraded keeps that release's limit: on 0.17.0's, a long holder's key or once marker still fails (`54000`).
- **A JSON Lines drain's relative directory** ([events](docs/events.md)) lands in the Host's project under
  `dotnet levee dev`, where `dotnet watch` reloads the project for every batch: exclude it, or set `Events:Directory`
  outside it.
