---
status: built
release: 0.24.2
from: the maintainer
---

# A link that keeps the reader's place

Built: `<HxLink Href="/orders?tab=billing">` in Levee.Web, a link to a page of the web's sent as a boosted navigation that
swaps the page's body in with the window left where it was (`hx-swap="innerHTML show:none"`), so changing a tab renders
the page on the server again without scrolling to the top. The runtime holds the document's height until the new page's
regions have fetched, so one shorter meanwhile never clamps the window, and shows the last tab clicked whichever answers
first, aborting nothing. `Href` is a page of the web's, from its root, the mount added;
anything else refuses to render. A link writing `hx-swap` by hand is told to let `<HxLink>` write it (LEVEE035)
([Moving between pages](../web.md#moving-between-pages)).

**Why:** a tab is the same page with another query. Followed as a link it's a full navigation, which scrolls to the top,
and the one way htmx keeps the place, a swap that shows nothing, is `hx-swap`, which LEVEE035 refuses written by hand, so
a web had no way to write it. The body is swapped, not morphed: a morph keeps an element by its id, so a region the new
page renders as a placeholder would never fetch again and the old page's stream would stay open.
