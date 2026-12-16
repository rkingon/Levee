---
bump: major
---

## Upgrading
- **Under `dotnet levee dev`, a start scheme Levee's dev provider can't stand in for refuses the start:** one that's
  neither OAuth 2.0 nor OpenID Connect is named in `Identity:Dev:Real` in the Host's `appsettings.Development.json`, its
  own settings then used. Outside dev, a scheme's handler still needs what it asks for (`Google:ClientId` and
  `Google:ClientSecret` in a Host that registers `.AddGoogle(...)`, else every request is 500), a pipeline fixture's
  placeholders among them ([deploying](docs/deploying.md#from-015-to-016)).

## Levee.Identity
- **Under `dotnet levee dev`, Levee's dev provider stands in for every external scheme**: those added at start
  (Google, Microsoft, any OAuth 2.0 or OpenID Connect handler) and those the app supplies. Its page, `/dev/sign-in` unless
  `o.Paths.DevSignIn` moves it, names who signs in, and the scheme's own handler and callback bring them back, so provisioning, vouched addresses,
  routing, a guest's merge and `Decides` run as they would; nothing is registered with the real provider: a scheme
  added at start needs no client id or secret, and one the app supplies names its client id as before
  ([sign in](docs/dev.md#sign-in)). `Identity:Dev:Real` names a scheme that stays the real provider. Composed only where
  dev handed the Host its collector, in Development; a start scheme that's neither OAuth 2.0 nor OpenID Connect, and not
  named real, refuses the start.

## Levee.Cli
- **`dotnet levee dev signin [WEB] --as EMAIL|SUBJECT [--scheme] [--tenant] [--client] [--path]`:** arms the next
  sign-in through the dev provider, good once for two minutes, and opens the web's sign-in (`/sign-in` unless `--path`
  names where the web moved it).

## Docs
- **[Developing locally](docs/dev.md#sign-in):** signing in under dev, and which schemes stay real
  ([the decision](docs/decisions/a-dev-provider-stands-in-for-every-external-scheme.md)).
