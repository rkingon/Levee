---
status: held
release: 0.0.1-alpha.6.3
from: a consumer
---

# A suspended organization refuses its projects' operations

Held as the app's `IAdmission`: it reads the project's organization through a port and refuses with a code it declares
(`[Refuses]`), in the operation's transaction, before the handler runs.

**Why:** what suspends an organization (a missed payment, an operator's hold, a trial ended), what a suspended one may
still do (read, export, pay), and what it's told differ per product. Admission is where a per-app rule over the
operation's own data already goes.
