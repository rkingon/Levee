---
status: held
release: 0.12.2
from: a consumer
---

# A region that shows its own content when its fetch fails

Held: a region's failed fetch is the page's, shown by the layout's `<levee-failure>` with the problem, the region keeping
what it showed; a fragment that can fail in a way its page shows in place answers that as its own content.

**Why:** a failure the region showed alone would be one the page around it never knew of, and what to show is the
fragment's to render, where its data is.
