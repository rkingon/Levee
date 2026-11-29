---
status: built
release: 0.0.1-alpha.1
from: a consumer
---

# Who owns a public, customer-facing API?

The app, in a `Projection` project.

**Why:** Routes, resources, versions and deprecation are a product's contract, not a framework's. Levee's `/ops` is
internal: the app's own clients and agents. A Projection sees only Kernel and Contracts, so it can only map HTTP onto
operations and send them through the dispatcher; `LeveeProblems` makes its failures the same as `/ops`'.
