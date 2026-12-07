---
status: built
release: 0.10.0
from: a consumer
---

# Levee.Testing reads a scope's billed sends

Built: `LeveePostgres.BilledSendsAsync(scope)` is every billed send recorded in a scope (a tenant's key, `""` for an
unscoped operation's), oldest first, as the `BilledSend` an `IBilledSends` read gets, origin, connection and retry
included. The scaffold's `PipelineFixture` has it as `BilledSendsAsync(tenant)`. It reads as the app's role, never the
owner, with every setting the record's policy reads set as an operation of that scope's unit of work sets them, so
row-level security holds it to the scope as it holds a handler's read. A platform operation's sends, under no scope,
aren't read by it: in a fixture every test shares, every scope's sends are every test's, and a platform operation's
own `IBilledSends` read is what asserts them.

**Why:** a pipeline test asserting what its operation was billed for had raw SQL on Levee's table as the owner, past
the policy that holds the app, or an operation of the app's written only to read them. `BilledSendRecorder` covers an
adapter alone, in memory; this is its counterpart for the database.
