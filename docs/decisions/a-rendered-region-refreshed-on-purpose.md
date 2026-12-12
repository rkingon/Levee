---
status: open
release: next
from: the maintainer
---

# A rendered region refreshed on purpose

Open, slotted into [0.14.0](../roadmap.md#0140): a plain region whose first paint is its fragment (`HxRegion Rendered`)
carries no `hx-get`, since htmx fetches a triggerless one on every click inside it, and an app can't add its own trigger
(LEVEE035 keeps a region's htmx attributes the region's). So nothing refreshes it but a form or button that targets it.
A Levee-owned event (e.g. `hx-trigger="levee:refresh consume"`) lets an app refresh it on purpose: from a write's answer,
another element, or the client.

**Why:** a server-rendered region is one that changes; one only a button inside can refresh can't follow what changed
elsewhere on the page.
