---
bump: patch
---

## Levee
- **A dev trace names the login each statement ran as:** `dotnet levee dev trace` and the UI show `as <login>` beside each
  statement (`role` in JSON), the login its connection signed in as, for a data source `LeveeDataSource.Create` built in Development,
  whatever name the app gives it; one built otherwise names none, unless the app gives it the name of one Levee
  built, whose login it's then said as ([trace](docs/dev.md#trace)).

## Levee.Http
- **A recorded provider's replayed answer reads `replayed`, not `captured`:** an answer from `.levee/recordings` (a
  second `--record` send, a stand-in's `Vendor.Recorded()`) is a trace step of its own kind; in JSON its disposition stays
  `captured` with `replayed: true` beside it, so a collector before 0.17.1 still reads it ([providers](docs/dev.md#providers)).

## Levee.EntityFrameworkCore
- **A transaction pool's route is read without Npgsql's internals:** a host's own port is split off as Npgsql 10 does,
  in Levee's own code; a single socket path with a colon in it (`/run/pg:x`, `@pool:6432`) is now one route as Npgsql
  reads it, where it was refused or mistaken, and a port Npgsql refuses (`db:0`, `db:port`) is no route.
