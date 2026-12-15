---
status: built
release: 0.0.1-alpha.6.4
from: a consumer
---

# A web's pages at `/{org}/{project}` under `[Authorize]` lost their CSS and JS

Built: `AddLeveeWeb` serves what a web's pages link ahead of the app's whole pipeline, its routing, sign-in and
middleware included. That's `/_vite/` in Development, its HMR websocket included, and `/dist/` everywhere else, where
only the build answers, never its `.vite/` manifest. It serves them once `MapLeveeWeb` has mapped the web. An app writes
nothing new, and `UseAuthentication`, `UseAuthorization`, then `MapLeveeWeb` stays the order.

**Why:** `WebApplication` routes first, so a page matched an asset before anything `MapLeveeWeb` adds could serve it.
`/_vite/src/main.css` is `/{org}/{project}/{mode}`: signed out, `[Authorize]` challenged it, and signed in, the app's
middleware read it as a page. In production `UseStaticFiles` steps aside for a matched endpoint, so a built asset was
answered with the page itself. Route constraints can't help the app, since a page's route takes no regex and
`nonfile` misses `/_vite/@vite/client`. Two other shapes were weighed:

- **A `UseLeveeWebAssets()` the app calls before `UseAuthentication`:** public API, plus an order that a rule would then
  have to hold.
- **An endpoint for each prefix:** a literal first segment does outrank the pages, but the app's middleware still runs
  on every asset. `ShortCircuit()` skips it, but then the asset is served from inside an endpoint. `UseStaticFiles`
  declines a request with a matched endpoint, and the HMR websocket would come ahead of `UseWebSockets`.

Ahead of the pipeline, the assets also skip what the app puts in it. Forwarded headers and HTTPS redirection don't matter
for files named by their hash. The app's response compression does, so a web's assets are compressed at the proxy or CDN
in front of it.

Since then, the build answers as routing finds it instead, at once (`ShortCircuit()`, the request handed to
`UseStaticFiles` as no endpoint's): only the pipeline knows a mount the app takes off itself (`UsePathBase`), and a build
served ahead of it answered nothing under one, or took a route of an app mounted at `/dist`
([every route under its mount](every-route-at-the-apps-path-under-its-mount.md)). What's held here holds there: no page
matches an asset, no challenge answers one, no middleware of the app's reads one. Development's Vite stays ahead.
