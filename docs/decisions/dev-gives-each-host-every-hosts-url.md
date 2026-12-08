---
status: built
release: 0.11.0
from: a consumer
---

# `dotnet levee dev` giving each Host every Host's URL

Built: `dotnet levee dev` gives each Host it runs, listening or not, and the app's Tool (as dev provisions with it, and
`dotnet levee dev tool`) every listening Host's URL as `Levee:Hosts:<Host>`, by the name dev lists the Host by
(`Levee:Hosts:Api`, the variable `Levee__Hosts__Api`), beside every web's as
[`Levee:Webs:<Web>`](dev-gives-each-host-every-webs-url.md) and in the same variables. Which URL is the webs' rule
unchanged: where it listens this run, else the URL dev last gave it (`.levee/dev-urls.json`), else the first its
`launchSettings.json` pins, unless dev has given that port to anything else; with neither, none. A Host gets its own URL
too, so with one Host it's given only its own: the set is one, given alike to every Host and the Tool, so code reading
`Levee:Hosts:Api` reads the same wherever it runs, and the Api builds a link to itself from it. A Host that doesn't listen
(a Worker) has no URL and no key. A web is still given only `Levee:Platform`. Two projects that listen whose names dev
lists alike, ignoring case, a Host's and a web's included, refuse the run, as two webs did: dev runs each by that name
(`dotnet levee dev Site`, `--port Site=`), so one would be taken for the other; so does a listening Host's name with `__`.

**Why:** 0.10 gave each Host every web's URL; a Host that calls another Host (a gateway calling the API, a worker Host
calling the platform) still configured its URL by hand, as a port typed into its settings that `dev` moves when it's
taken.
