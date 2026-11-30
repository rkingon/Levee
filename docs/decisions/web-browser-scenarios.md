---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# Levee.Web's runtime tested in a browser

Built: `Levee.Web.Tests` drives the sample web, served over HTTP by Kestrel on a free port with a stub platform that
holds a page's stream open, in Chromium, Firefox and WebKit through Playwright: a focused button whose action changes
takes the label and URL a click and a push bring; a fragment whose platform call is slow is shown whole once it answers;
a push updates an open page with no fetch of its own; a form refused keeps what was typed and focuses the invalid field;
a navigation that cuts a swap's view transition short is no page error; and a popover menu and a `<dialog closedby="any">`
open and close with no script. Each test fails on whatever the page throws, rejects unheard or logs as an error. An
engine that isn't installed skips its tests, saying how to install it; CI installs all three and sets
`LEVEE_BROWSERS=required`, so there a missing one fails. The runtime's own tests still run its modules in happy-dom for
what a browser isn't needed to show.

**Why:** the morph's policy, focus after a swap, view transitions and the live stream are what a browser does, and a DOM
of Node's has none of them as a browser has them: the first trial on the web found a focused button that kept a stale
label after a morph and transitions whose skips surfaced as unhandled rejections, neither of which happy-dom could show.
