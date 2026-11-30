---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# A web's scripts are custom elements

Built: every script in a `Levee.Web` web is a light-DOM custom element extending `LeveeElement`, one per file named for
its tag, loaded the first time a page shows the tag. Not behaviors an attribute names (`data-behavior`), and not
Stimulus.

**Why:** Four strategies were built against the same 30 scenarios (money inputs, stacked enhancements, clones, toasts,
live morphs, menus, leaks, boosted steps, autocomplete, drag and drop, validation, a dialog, an unsaved-changes guard).
Behaviors as two apps wrote them failed six, and the six fixes, each reaching into htmx or idiomorph, made them a
lifecycle runtime: a document-wide `MutationObserver` rebuilding what the browser gives a custom element
(`connectedCallback`, `disconnectedCallback`, `attributeChangedCallback`), for Levee to own forever. Stimulus is that
runtime as a dependency, about 10 KB more on every page, its targets and values typed only by `declare`, a misspelled
`data-action` silent. An element is upgraded however its node arrives (a swap, a clone, a history restore, a morph that
moves it), so lazy loading falls out of the tag and cleanup out of the disconnect. Its cost is a wrapper: two
enhancements are nested elements, not two names on one native element, and an element that needs a form's htmx events
wraps the form. Neither app the trial was drawn from stacked enhancements on one element.
