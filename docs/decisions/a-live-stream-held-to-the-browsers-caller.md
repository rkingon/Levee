---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# An open tab still receiving the previous member's updates after the browser's account changed

A web's live stream is held to the browser's caller as well as to its credential. The page's `<HxLive>` says on the
stream's URL whom it was rendered for, the stream won't open as anyone else, and every `LeveeWebOptions.LiveRecheck` (the
platform's own 30 s) it asks the browser who's signed in there now. Someone else, or no one, and its last event is
`levee:closed` with `live.caller_changed`: nothing more is read or pushed for whoever it was, and the page loads again as
whoever is signed in, or as no one. A browser that doesn't answer before the next recheck has its stream ended, to open
again and be checked as it opens.

**Why:** the platform rechecks the credential the web's stream opened with, which stays valid when the browser signs in
as someone else in another tab; only the browser's next request carries that. Asking the browser, rather than ending
every stream to be opened again, costs a request per open page per recheck, not a render.
