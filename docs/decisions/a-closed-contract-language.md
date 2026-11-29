---
status: built
release: 0.0.1-alpha.3
from: an audit
---

# A closed contract language

The contract language is small enough that a type's schema is its parameter list, refused alike at build (LEVEE104) and
at start (the catalog).

**Why:** Round after round of the alpha.2 audit found value-losing shapes one by one (constructors, bases, casts,
fields, attributes); narrowing the language ends the chase.
