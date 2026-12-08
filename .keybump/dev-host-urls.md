---
bump: major
---

## Upgrading
- **`dotnet levee dev` refuses two projects that listen whose names it lists alike, ignoring case, a Host's and a web's
  included** (a Host `src/Acme.Site` beside a web `src/Site`), where it refused only two webs: dev runs each by that name
  (`dotnet levee dev Site`, `--port Site=`). Rename one of the projects.
- **`dotnet levee dev` refuses a Host that listens whose name has `__`**, which the variable `Levee__Hosts__<Host>` would
  split into sections, as it refused such a web. Rename the project without `__`.

## Levee.Cli
- **`dotnet levee dev` gives each Host and the Tool every listening Host's URL as `Levee:Hosts:<Host>`** (the variable
  `Levee__Hosts__Api`), its own included, beside every web's `Levee:Webs:<Web>`, chosen as a web's is: where it listens
  this run, else where dev last gave it, else its `launchSettings.json`'s, unless dev gave that port to anything else. A
  gateway calling the API, or a worker calling the platform, reads it instead of a port typed into its settings
  ([decision](docs/decisions/dev-gives-each-host-every-hosts-url.md)).
