---
status: declined
release: 0.0.1-alpha.5
from: the maintainer
---

# `Track("x", new { ... })`: an event by name and a bag of properties

Not built, and refused where it could be written (LEVEE119): an event is a `[ProductEvent]` record in Contracts, tracked
with `context.Track(new FirstInvoiceSent(...))`.

**Why:** A name compiles with a typo, a bag of properties can't be redacted by its marks, and neither is in the catalog,
so `diff` can't hold a change to it. A record is all three.
