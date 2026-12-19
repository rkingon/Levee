---
status: held
release: 0.12.2
from: a consumer
---

# Font preloads written by `<ViteAssets>`

Held: a font in the web's `ui/public/` keeps its file name, served beneath Vite's paths, which are `LeveeWebPaths`'s:
`Paths.DevelopmentAssets` in Development (`/_vite` unless the app moves it) and `Paths.Assets` once published (`/dist`
unless moved). The layout preloads it beside `<ViteAssets />` at the one its environment serves, read from
`IOptions<LeveeWebOptions>` (`/_vite/fonts/app.woff2`, `/dist/fonts/app.woff2` by default), never a path written by
hand. Reopened once a second app needs it.

**Why:** one app has asked, and which fonts are worth preloading is the page's to know.
