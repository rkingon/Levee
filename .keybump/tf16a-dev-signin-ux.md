---
bump: patch
---

## Levee.Identity
- **The dev provider's page signs people in from a browser:** it sends no referrer, so a browser posts its form as `Origin: null`,
  which the page refused, every choice a 403. The form now carries a token of the page's own, derived from its challenge's
  binding, and a post is refused without it or from another origin; `Origin: null` is taken with the token
  ([sign in](docs/dev.md#sign-in)).

## Levee.AspNetCore
- **A Host dev handed its collector says where it maps its operations:** `MapLeveeOperations` on the app answers
  `LEVEE-DEV-OPERATIONS` at the root with the paths of its operations, proved with the run's token over them, so the
  playground needs no path typed for a Host that moved them ([the UI](docs/dev.md#ui)).

## Levee.Cli
- **`dotnet levee dev ui --no-browser` and `dotnet levee dev signin --no-browser`** print the URL and open nothing, for a
  browser of your own: an agent driving one no longer loses the one-time URL to the system's browser.
- **The playground calls as anyone:** without claims or a token, the call carries no credential, so an operation anyone may
  call runs on any Host, a Host on Levee.Identity too, which refused every call without a token.
- **The playground calls where the Host says its operations are,** unless the call names a path, `/ops` for a Host that
  can't say; the answer names the path it went to.
- **A `dotnet levee dev` started in the background stops on SIGINT:** a shell without job control starts it with SIGINT
  ignored, which the runtime then left ignored, so SIGTERM alone stopped it. `$!` is the SDK's process that runs the
  tool, which passes on SIGTERM alone: `kill $!` ([the collector](docs/dev.md#the-collector)).
- **`dotnet levee dev --help` reads in sections:** its processes, ports, settings, environment, failures, database,
  collector, origins, providers and stopping, each a paragraph.
