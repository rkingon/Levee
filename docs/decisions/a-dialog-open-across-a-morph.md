---
status: built
release: 0.12.2
from: a consumer
---

# An open `<dialog>` reported dismissed across a swap with view transitions on

Built: a morph leaves a modal `<dialog>`'s `open` as the browser has it, as it leaves what an element owns: the server
renders it closed, and the reader opened it. Its content and its other attributes are still the server's. Escape, a click
on its backdrop (`closedby="any"`) and its own `command="close"` close it as before. A nonmodal dialog's `open` is the
server's, as any attribute: rendered open, a morph opens it, and rendered closed, closes it; so is a modal one's once the
reader closed it.

**Why:** view transitions weren't the cause. A dialog opened with `showModal()` in a row a push morphs lost `open` in
Chromium, Firefox and WebKit, with transitions on and off alike. Its `open` was gone, and so was the dialog from view,
while it was still modal, so the page behind it was inert and nothing could be clicked. `open` is set by `showModal()`,
`close()` and a command, so it's the browser's, never the server's to put back. Only while it's modal, though: a nonmodal
dialog the server opens and closes by what it renders was morphed that way before, and an app relying on it keeps it.
