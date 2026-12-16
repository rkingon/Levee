---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads a Host's settings from its configuration, composed as its default builder composes it:**
  `appsettings.json`, `appsettings.<environment>.json`, its user secrets in Development, the variables it inherits and its
  launch profile's, each read by the configuration's own provider. A key in any case, a number (`"Port": 6432`), a blank
  that wins over the value beneath it, and a login of any name are read as the Host reads them, and a login's `Host` and
  `Port` by `LeveeDataSource`'s own rule. A Host whose server is its own keeps its database.

## Levee.EntityFrameworkCore
- **A route is read as Npgsql reads it:** a connection taking a declared transaction pool's route is told by Npgsql's own
  reading of both connection strings: every alias of a key (`Server`, `User ID`), a host's own port (`db:6432`) split from
  it, its default port, the database named for the user where none is, and a socket's directory in its own case. Levee's
  core compares them and reads no provider's settings.

## Levee.Identity
- **The dev provider stands a scheme in by post-configuring its options:** under `dotnet levee dev`, a stood-in scheme's
  options are pointed at the dev provider by a post-configuration, so whatever options factory or monitor the app
  registers builds them as it would, and nothing of the app's is replaced. The app's own authentication service is
  decorated in place, its lifetime and the container's ownership kept, and every other registration of it kept. The
  start reads each stood-in scheme's options as its handler is handed them and refuses where they don't reach the dev
  provider alone (its endpoints, and the backchannel and discovery it gave them): a factory or monitor that skips the
  post-configuration, or a post-configuration of the app's after `AddLeveeIdentity` that points them back.
