---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# Both webs built into `bin/http:/localhost:5100/` and crashed under `dotnet levee dev`

Built: a web reads its Host's URL from `Levee:Platform` (the environment variable `Levee__Platform`), not `Platform`,
and that's what `dotnet levee dev` sets. A web written by an alpha.6 build before this reads `Platform`: it's
`builder.Configuration["Levee:Platform"]` now, in its `Program.cs`, and `"Levee:Platform"` in its page tests' `UseSetting`.

**Why:** every environment variable a build runs with is an MSBuild property, and `Platform` is MSBuild's CPU platform:
`dev` gave each web's `dotnet watch` the Host's URL as `Platform`, so it built for a CPU named by a URL, into a path
under it, and the runtime refused to load what it built, with an HRESULT and nothing else to go on. A key in Levee's
own section collides with no property MSBuild or the SDK sets, nor any setting an app has. A test holds every variable
`dev` sets to that, against MSBuild's own evaluation, and builds a web under them into its usual `bin/Debug`.
