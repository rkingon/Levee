---
status: built
release: 0.0.1-alpha.6.3
from: a consumer
---

# A Worker under `dotnet levee dev` ran as Production, and the list of where each listens never came

Built: `dev` tells a Host that listens from one that doesn't. A Host listens when it's on `Microsoft.NET.Sdk.Web`, unless
its project says `<LeveeDevListens>false</LeveeDevListens>` (a Web-SDK Host that runs only background services); a
web always does. One that doesn't gets no port, no `--urls` and nothing in `.levee/dev-ports.json`; it's up once its host
logs `Application started.` (dev raises `Microsoft.Hosting.Lifetime` to Information, as it does for the listening line),
one exiting before that is reported as failing before it started, and the list says it's `running (no HTTP)`. A web is
given the URL of the one Host that listens.

Each process's environment is its own. A Host that doesn't listen is a generic host, which reads `DOTNET_ENVIRONMENT`
alone: where that's unset, inherited and in its launch profile, dev sets it for that Host, to the
`ASPNETCORE_ENVIRONMENT` given, else `Development`. One that listens is as before: where neither variable is set, dev
sets `ASPNETCORE_ENVIRONMENT=Development`. Dev doesn't decide which of the inherited and the launch profile's values
wins: a Host is provisioned a database only when every value set for it says Development, so values that disagree
provision nothing rather than the wrong database.

**Why:** dev set only `ASPNETCORE_ENVIRONMENT`, which `Host.CreateApplicationBuilder` doesn't read, so a Worker ran as
Production; and dev waited for every process's "Now listening on:", which a Worker never logs. `Web` keeps meaning a
Levee web, which is what provisioning and the URL wiring key on; listening is separate.

Not built: reading a Host's code to find which builder it uses. The SDK says it for nearly every Host, and the property
says it for the rest.
