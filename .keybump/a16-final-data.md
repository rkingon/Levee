---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` reads a Host's environment file as the Host spells it:** `DOTNET_ENVIRONMENT=development` reads
  `appsettings.development.json`, as the Host does on a file system whose names have a case, in every read that decides
  the Host's database and its logins.

## Levee.EntityFrameworkCore
- **A host list is held to every route it may take:** a connection whose `Host` lists several (`pool1,pool2`) is refused
  where any of them, with its own port or the string's, takes a declared transaction pool's route.

## Levee.Identity
- **The dev provider holds a challenge to the options its handler is handed:** the client and callback the picker checks a
  stood-in scheme's challenge against are read from its options as the start checks them, so a callback the app moves
  after `AddLeveeIdentity` is the one expected; an OpenID Connect scheme whose flow is no longer a code by query refuses
  the start.
- **A dev sign-in's log names its scheme alone:** who signed in is no longer written to the Host's log.
