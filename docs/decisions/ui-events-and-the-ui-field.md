---
status: open
release: 0.0.1-alpha.5
from: the maintainer
---

# Events from the page, and what the `ui` field holds

Open, for alpha.6's `Levee.Web`: the page and element a request came from (an htmx trigger's name, the page's route
template), and events a page declares, on the reserved `ui` field, null until then.

**Why:** What the page knows is the web's to stamp, and it has no web yet; the field is reserved so the shape doesn't
change when it does.
