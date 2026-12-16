---
bump: minor
---

## Levee.Cli
- **`dotnet levee dev` runs the checkout's collector** on 127.0.0.1, with a token new each run, and hands each Host it
  runs in Development its URL and token (`LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`), removing both from every other
  process it starts; a second `dotnet levee dev` of the checkout joins it ([the collector](docs/dev.md#the-collector)).
- **`dotnet levee dev trace` and `dotnet levee dev inbox`** read what the Hosts did and the deliveries they captured;
  **`dotnet levee dev ui`** opens the collector in a browser at its checkout's own origin, through a URL good once.
- **`dotnet levee dev --named-origins`:** each web at its own name under localhost (`http://site.localhost:<port>`),
  so its cookies are its own ([origins and cookies](docs/dev.md#origins-and-cookies)).

## Levee.EntityFrameworkCore
- **A Host handed dotnet levee dev's collector sends it what each call did**, with nothing to register; one handed it
  outside Development, or handed half of it, refuses to start.

## Levee.Web
- **A web's host forwards no cookie to its Vite in Development:** the site's cookies grown large no longer have Vite
  answer `431` for every module.

## Docs
- **[Developing locally](docs/dev.md):** the collector, and what stands in under `dotnet levee dev` for what the app
  doesn't own ([the decision](docs/decisions/local-development-stands-in-for-what-the-app-doesnt-own.md)).
