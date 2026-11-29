---
status: open
release: 0.0.1-alpha.6
from: the maintainer
---

# Levee.Web's runtime tested in a browser

Open: the runtime's lifecycle (an element connected and disconnected through swaps, morphs and history), the morph
policy and the page-wide elements are exercised by the web strategies trial's browser scenarios, not yet by Levee's own
tests. Levee's tests build a web with the package (Vite through its MSBuild target, the plugin's rules, the runtime
typechecked) and serve it through `WebApplicationFactory`, without a browser.

**Why:** Playwright and its browsers aren't part of Levee's build or CI yet; adding them is its own change, with
the trial's scenarios as its starting set.
