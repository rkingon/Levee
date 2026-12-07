---
status: built
release: 0.9.1
from: a trial
---

# `dotnet levee dev` ignoring a Host's https launch URL

Built: dev reads the URLs of the launch profile `dotnet watch` runs (`commandName: Project`), https as given beside http.
It listens on all of them, on localhost. A web is sent the http one where there is one. Each port is held free before the
run, the app's Postgres kept off all of them. A port dev picks is announced as it's picked, with how to pin one. Dev also
names its database, and says each project as the first build finishes it.

**Why:** third-party clients need an https issuer, so a Host developed with them names an https URL, and dev silently put
it on an http port of its own choosing. A port is still only known to be free when it's checked, so one taken in between
fails at the Host's start, as it would under `dotnet run`.
