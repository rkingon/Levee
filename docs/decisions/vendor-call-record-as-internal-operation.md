---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# Write a paid vendor call's record even when its operation rolls back

Send an internal operation for the record, from a Composition class behind an interface of Application's that the
handler takes, so the record commits in a unit of work of its own: authorized, scoped, audited. A billed vendor send's
record is no longer this shape: Levee.Http writes it itself ([a send the vendor bills for](billed-provider-sends.md)).
This stays the shape for any other record that has to outlive its operation's rollback (an attempt counted, a refusal
kept).

**Why:** That record is its own unit of work, so it's its own operation: authorized, scoped, audited. The audit rows are
correct, not noise. A vendor's bill moved to Levee in 0.0.1-alpha.5.1 because the record has one right place, before the
wire, that only the client sees; any other record's place is the app's to decide.
