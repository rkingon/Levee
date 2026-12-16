---
bump: patch
---

## Levee.Cli
- **A web beside several listening Hosts:** `dotnet levee dev` gives it no `Levee:Platform`, since which Host's catalog it
  calls isn't dev's to choose, and now says so for each web whose own settings set none, with the Fix: set
  `Levee:Platform` in its settings for the environment it runs in, the Host's port pinned, or run the web with one Host. A
  generated web's refusal no longer says to run `dotnet levee dev` (it may already be under it): set `Levee:Platform`
  ([webs](docs/web.md#the-dev-loop)).
- **The scaffold Host's authentication comment** says what holds outside Development: no scheme, so every caller is
  anonymous until the app's own authentication is wired, not that the Host refuses to start.
- **The dev UI's playground** says a Development token is read by a Host that registers `AddLeveeDevelopment()`, true of
  a Host on API keys alone.

## Docs
- **From 0.17.0 to 0.17.1:** a 0.17.1 Host starts on the schema before the release's migration and serves as 0.17.0
  does there, a long holder still failing; run the Tool first ([deploying](docs/deploying.md#from-0170-to-0171)).
