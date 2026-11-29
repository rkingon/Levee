---
status: declined
release: 0.0.1-alpha.6
from: a trial
---

# A default `display: block` for every element

Declined: a custom element is inline, as the browser makes it, and a web says otherwise on the tag
(`<x-money class="block">`) or in `main.css`.

**Why:** CSS can't select "every custom element" once it's defined; `:not(:defined)` stops matching as the module
loads, so a default there shifts the layout the moment the element upgrades. A rule per element is the web's, where its
markup is.
