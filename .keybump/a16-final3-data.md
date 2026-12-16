---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` names a web's client as the web reads it in the one environment it runs in:** its launch
  profile's environment over the one it inherits, its user secrets only in Development; where the web is given both
  environment variables and they differ, no client is named, so `dev signin` asks for `--client`.

## Levee.Identity
- **The dev provider's start check takes an OpenID Connect audience as the handler does:** by the token validation's own
  audience check, so a trailing slash and an audience validator of the app's own are honoured.
