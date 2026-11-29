---
status: declined
release: 0.0.1-alpha.4
from: an audit
---

# What LEVEE002 holds for a Tool

The claim was narrowed rather than the rule extended: LEVEE002 holds what the Tool's own code names, and the
`AddX`/`MapX` split is the convention.

**Why:** A Tool calling a Composition method that maps the Projection (`MapApp`) names nothing of the Projection's in
its own code, and that method's body is another assembly's, which the Tool's build can't read. A generated list of
mapping methods would still miss a delegate the Composition hands out.
