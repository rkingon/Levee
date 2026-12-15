---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads where a login is reached as the Host does:** a Host whose login has a `Host` or `Port` of its
  own under `Postgres:Logins` (a pooler in front of the database) keeps its database, as one naming `Postgres:Host` does.
  Dev gave it the database it provisions, whose settings that login's own then overrode, so the Host connected to its
  own server with the provisioned database's name and roles.

## Levee.EntityFrameworkCore
- **A subscription's start check reads the context's own connection by its route:** a context whose connection no data
  source Levee made made (a connection string) is refused where its route (host, port, database and user) is one a
  declared transaction pool the Host holds takes, as a listener handed to `AddLeveePostgres` already was.

## Levee.Identity
- **The dev provider decorates the Host's authentication service and options factory:** under `dotnet levee dev`, an
  app's own `IAuthenticationService` or `IOptionsFactory<>`, registered before sign-in's, still answers for every scheme
  and every options type; only a stood-in scheme's challenge is marked and its handler's options pointed at the dev
  provider. An app's own options factory validates a scheme's options before the dev provider's word, so a stood-in
  scheme then keeps a client id and secret set.

## Repository
- **The hot-tenant load scenario fails where its lock sampler fails:** a sampler's query or connection failure was
  written as no session waiting.
- **A replay through a webhook's own route is tested as the app's role:** signed with its connection's key and verified
  by its source's own verifier, and refused where no scheme dev signs with verifies or no connection has the keys.
