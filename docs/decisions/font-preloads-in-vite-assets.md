---
status: held
release: 0.12.2
from: a consumer
---

# Font preloads written by `<ViteAssets>`

Held: a font in the web's `ui/public/` keeps its file name, served under Vite's base: `/_vite/` in Development and
`/dist/` once published (`/_vite/fonts/app.woff2`, `/dist/fonts/app.woff2`), and the layout preloads it beside
`<ViteAssets />` at the one its environment serves. Reopened once a second app needs it.

**Why:** one app has asked, and which fonts are worth preloading is the page's to know.
