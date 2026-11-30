---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A dialog closed by a click outside it, in Safari

Built: a dialog that takes the page is `<dialog closedby="any">`, opened by its button with `commandfor` and
`command="show-modal"` and closed by its own with `command="close"`: Escape and a click on its backdrop close it, with no
script. Levee's browser tests hold it in WebKit as in Chromium and Firefox, beside a popover menu (Escape, a click
elsewhere). No runtime fills it in.

**Why:** WebKit has `closedby` and invoker commands (Playwright's WebKit 27.2), so the markup is the whole of it. A
browser without `closedby` still closes a modal dialog on Escape and by its own button, and only a click outside is lost,
which is why the dialog keeps its close button; a script that reimplements light dismiss would be an element on every
page for a browser that's catching up. One without invoker commands doesn't open it at all, so a web that serves such a
browser opens its dialog from an element (`showModal()`), and `closedby` closes it the same.
