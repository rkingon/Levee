---
status: open
release: 0.0.1-alpha.6
from: the maintainer
---

# Levee.Web's runtime tested in a browser

Open: the runtime's lifecycle (an element connected and disconnected through swaps, morphs and history), the morph
policy and the page-wide elements are exercised by the web strategies trial's browser scenarios, not yet by Levee's own
tests in a browser. Levee's tests build a web with the package (Vite through its MSBuild target, the plugin's rules, the
runtime typechecked) and serve it through `WebApplicationFactory`, without a browser; the runtime's own tests run its
modules as a web's dev server serves them in happy-dom, a DOM of Node's: an element's connection through a move with and
without `moveBefore` (which happy-dom lacks, so the test gives it the browser's), the morph's policy over what an element
owns, its development warnings, and htmx's view transitions.

**Why:** Playwright and its browsers aren't part of Levee's build or CI yet; adding them is its own change, with
the trial's scenarios as its starting set.
