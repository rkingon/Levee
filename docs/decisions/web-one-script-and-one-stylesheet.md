---
status: held
release: 0.0.1-alpha.6
from: the maintainer
---

# A web with more than one Vite entry

Held: a web has one script entry, `ui/src/main.ts`, and one stylesheet, `ui/src/main.css`, which `levee()` builds and
`<ViteAssets />` links on every page. A page's own script is an element, loaded the first time the page shows its tag; a
page's own styles are Tailwind's classes in its markup, or rules in `main.css`.

**Why:** an entry per page is how a web drifts into scripts that run because a page loaded rather than because markup
asked: the elements load lazily by tag, so a second entry saves nothing, and one place for the host and the plugin to
agree on is one place they can't disagree. An app with two genuinely different surfaces has two webs.
