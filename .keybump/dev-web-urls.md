---
bump: minor
---

## Levee.Cli
- **`dotnet levee dev` gives each Host and the Tool every web's URL as `Levee:Webs:<Web>`:** by the name dev lists the
  web by (`Levee:Webs:Site`), where it listens this run, else the URL dev last gave it (kept in `.levee/dev-urls.json`),
  else its `launchSettings.json`'s;
  `dotnet levee dev tool` gives the Tool the same, so it registers each web's sign-in redirects where the web runs
  ([the decision](docs/decisions/dev-gives-each-host-every-webs-url.md)).

## Docs
- **The docs' Tool registers the web's client from `Levee:Webs:Site`**, its redirect `/signin-oidc` and signed-out
  address `/signout-callback-oidc` under it, rather than two typed addresses ([Sign-in](docs/sign-in.md#clients)).
