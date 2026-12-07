---
status: held
release: 0.8.0
from: the maintainer
---

# A child's changes read back

Held: `IAggregateHistory` answers who, when and through which operation; what changed on each child row is in the
audit (`levee_audit_part`, by its table and key, each property it set from what to what), which the app's role reads in
SQL, in its own scope ([history](../aggregates.md#history)). Reopened when an app reads them often enough to want them
typed.

**Why:** A typed answer per property needs the domain's types read back from what was stored. A root's own properties
aren't kept property by property either.
