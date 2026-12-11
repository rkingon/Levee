---
status: held
release: next
from: a consumer
---

# Font preloads written by `<ViteAssets>`

Held: a font in the web's `public/` keeps its URL, and the layout preloads it beside `<ViteAssets />`. Reopened once a
second app needs it.

**Why:** one app has asked, and which fonts are worth preloading is the page's to know.
