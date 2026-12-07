---
status: built
release: 0.10.0
from: a consumer
---

# Every web's URL given to each Host under `dotnet levee dev`

Built: `dotnet levee dev` gives each Host it runs, listening or not, and the app's Tool (as dev provisions with it, and
`dotnet levee dev tool`) every web's URL as `Levee:Webs:<Web>`, by the name dev lists the web by (`Levee:Webs:Site`, the
variable `Levee__Webs__Site`): the reverse of the Host's URL a web reads as `Levee:Platform`. A web dev runs has the URL
it listens on this run. One it doesn't (`dotnet levee dev Host`, or `dev tool`, which runs none) has the URL dev last
gave it, where a dev still running it listens, else the one its `launchSettings.json` names, unless dev has given that
port to anything else (a process of this run, another project, the database); with neither, dev sets none, and what the
Host's or Tool's own settings say stands. Dev keeps every URL it gives a project in `.levee/dev-urls.json`, beside the
ports file, since a port alone says neither its scheme nor the https a project listens on beside it. Two webs whose names
differ only in case, or a name with `__` (which a variable's name splits into sections), refuse the run. The docs' Tool registers the web's sign-in client from it, at `<url>/signin-oidc` and
`<url>/signout-callback-oidc`, and a deploy sets the same key.

**Why:** a Host needs its webs' URLs (a web client's redirects at sign-in, links in what it sends, CORS) and had them only
as ports typed into its settings, which `dev` moves when they're taken; the Tool registers the redirects, so it needs
them during setup too. A key in Levee's section collides with no MSBuild property, as
[`Levee:Platform`](a-webs-host-url-is-levee-platform.md) doesn't, and a Host's own launch profile still wins under
`dotnet watch`, as for every variable dev sets. The URL dev last gave a web comes before its `launchSettings.json`'s, so
a `dev tool` verb that registers redirects matches a web a `--port` moved. Reserving the port a `launchSettings.json`
names for a web not run, so a Host run alone never takes it, isn't part of this: dev only declines to name it as the web's.
