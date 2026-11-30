---
status: held
release: 0.0.1-alpha.6
from: a trial
---

# An editor-heavy screen, rendered in the browser, in a Levee web

Held: Levee.Web renders on the server. A screen whose every keystroke changes a large model the browser holds (a document
editor, a diagram) is an island: a component library (Preact, React, Lit) renders it into the children of an element
that owns them (`static override readonly owns = 'children'`), mounted in `connected(signal)` and unmounted as the signal
aborts. It starts from a field the server rendered, writes its model back to it, and the form it's in saves it with
htmx. Or it's a separate frontend, a `Web` project that doesn't reference `Levee.Web`: still held thin by the role, but
not by `Levee.Web`'s rules. Forms, lists, dashboards and live status stay server-rendered.

**Why:** a round trip per keystroke is too slow for such a screen, and a morph would fight a model the browser holds, so
rendering it on the server isn't the answer. Opening Levee.Web to client rendering isn't either: the server would stop
being the one source of what a page shows. An island keeps the boundary in one element. LEVEE031 holds a web's own code,
which never writes HTML or builds DOM itself. What a library renders into children the element owns is the library's,
as Chart.js's canvas already is, so the rule allows an island as it stands. The island is still held where it matters:
it fetches nothing of its own (LEVEE032), and its library's weight counts against every page that shows it (LEVEE034).
