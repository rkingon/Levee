---
status: open
release: 0.0.1-alpha.5
from: the maintainer
---

# A child's changes read back

Open: the audit keeps each child row a write saved, by its table and key, with each property it set from what to what
(`levee_audit_part`), but [`IAggregateHistory`](aggregate-history.md) still answers who, when and through which
operation, not what changed. Waits for an app that reads them; until then the app's role reads them in SQL, in its own scope
([history](../aggregates.md#history)).

**Why:** A typed answer per property needs the domain's types read back from what was stored. A root's own properties
aren't kept property by property either.
