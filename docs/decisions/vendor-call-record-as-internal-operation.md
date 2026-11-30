---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# Write a paid vendor call's record even when its operation rolls back

Dispatch an internal operation for the record, as the system, from a Composition class behind an interface of
Application's that the handler takes, with who caused it (the caller's subject) a field of its input, so the record
commits in a unit of work of its own: authorized, scoped, audited
([Operations](../operations.md#a-record-that-outlives-its-operations-rollback)). A billed vendor send's
record is no longer this shape: Levee.Http writes it itself ([a send the vendor bills for](billed-provider-sends.md)).
This stays the shape for any other record that has to outlive its operation's rollback (an attempt counted, a refusal
kept).

**Why:** That record is its own unit of work, so it's its own operation: authorized, scoped, audited. The audit rows are
correct, not noise. It's the platform's bookkeeping about the caller's act, as the audit is: run as the caller, the access
policy would have to grant every caller the right to write it, and the audit would show them writing what they never
asked to, so the caller is its data. Both agents of the alpha.5 trial carried the caller so, unprompted. A vendor's bill moved to Levee in 0.0.1-alpha.5.1 because the record has one right place, before the
wire, that only the client sees; any other record's place is the app's to decide.
