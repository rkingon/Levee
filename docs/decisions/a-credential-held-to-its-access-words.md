---
status: built
release: 0.8.0
from: the maintainer
---

# A key or a client limited to some operations, held by the policy

Built: a credential Levee issues (an API key, a registered client) carries the operations' access words it was given, and
the dispatcher holds its caller to them: an operation whose access it wasn't given is `access.not_granted`, and a scope's
credential runs only in its own scope key, whole, or in no scope (`scope.violation`), whatever the policy grants. Its
record is an `IAccessLimitedPrincipal` whose `Access` is the positional parameter LEVEE044 holds, so the policy can read it
and no record can widen it; a job or a process its caller enqueues keeps the limit and runs held to it. A key is issued only
words some operation declares and its issuer holds: a member, by its role there; a credential, by its own.

**Why:** with the limit in the policy, each app's policy would have to remember it for every grant, and a grant that forgot
it, or a record that dropped it, would let a key do whatever its tenant may. The scope key held whole is the same: a live
credential reaching test is the policy's mistake to make once, so it's Levee's. A registered client gets the same shape, so
every caller that isn't a person is held one way.
