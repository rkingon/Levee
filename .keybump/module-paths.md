---
bump: major
---

## Upgrading
- **Levee's dev provider's page is `/dev/sign-in`, not `/_levee/dev/sign-in`:** `AddLeveeIdentity(..., o => o.Paths.DevSignIn
  = "/<your-path>")` moves it; a test or bookmark that named the old path names the new one. A Host whose provider page
  answers one segment beneath it under `dotnet levee dev` is refused as it maps, the message naming the override ([deploying](docs/deploying.md#from-016-to-017)).
- **A consent's `returnUrl` is the browser's path, mount and all:** under `/app`, `LeveeConsent.Begin(..., "/app/things")`;
  one outside the mount, or a fallback, goes to `/app/`, as a web's sign-in's does. At the site's root, nothing changes ([deploying](docs/deploying.md#from-016-to-017)).
- **`dotnet levee dev` and the Host it runs are upgraded together:** the collector's proofs are asked by the
  `LEVEE-DEV-HELLO` method, which a Host from before answers with nothing ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Identity.Host
- **`LeveeIdentityPaths.DevSignIn`:** where Levee's dev provider asks who signs in under `dotnet levee dev`, `/dev/sign-in`
  unless moved ([decision](docs/decisions/every-route-0-17-maps-at-the-apps-path.md)).

## Levee.AspNetCore
- **No `/_levee/dev/hello`:** a webhook's replay and the playground ask the Host to prove it's the run's by a method of
  their own, the webhook's at the Host's root naming no route or connection, the operations' at their own path.
- **A consent's return address is held to the Host's mount**, as in a web.

## Levee.Web
- **A consent's return address is held to the web's mount**, as its sign-in's is.

## Levee.Cli
- **The playground calls the operations where the Host put them:** `/ops`, or the path named beside the Host and kept.
- **`dotnet levee dev signin` opens the web's `/sign-in`** unless `--path` names another, as the page's sign-in does.
