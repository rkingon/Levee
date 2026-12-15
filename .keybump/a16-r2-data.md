---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads a Host's settings as the Host does:** each settings file through the configuration's own JSON
  provider (a number, `"Port": 6432`, as any scalar), layered under the launch profile and the environment as the Host
  layers them, and every login they name, not only those dev gives. A Host whose login of any name is reached at a `Host`
  or `Port` of its own keeps its database.

## Levee.EntityFrameworkCore
- **A route is read as Npgsql reads it:** a connection taking a declared transaction pool's route is told by Npgsql's own
  reading of both connection strings, every alias of a key (`Server`, `User ID`), its default port and the database named
  for the user where none is; Levee's core compares them and reads no provider's settings.

## Levee.Identity
- **The dev provider keeps what it decorates as the app registered it:** the app's own authentication service keeps its
  lifetime, the container making and disposing it as before, and an options factory the app registered for one options
  type (`IOptionsFactory<GoogleOptions>`) is decorated as the open one is. One registered after `AddLeveeIdentity` that
  answers for a stood-in scheme's options, so they'd still reach the real provider, refuses the start.
