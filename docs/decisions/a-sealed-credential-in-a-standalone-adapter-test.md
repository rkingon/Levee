---
status: held
release: 0.12.0
from: a consumer
---

# A `Sealed<TCredential>` for an adapter's test of its own

Held: `Levee.Testing` makes no `Sealed<TCredential>` that opens outside Levee's unit of work. An adapter whose port takes
one is tested through the pipeline: the test connects the tenant's account through its operation, so the credential is
sealed under its row as in production, then sends the operation that reaches the adapter over `AddLeveeVendorWire`
([Testing an adapter](../testing.md#testing-an-adapter)).

**Why:** a sealed credential opens only under the row it was sealed for, in a unit of work, and its opening is recorded.
That's what keeps it from being copied to another row or read outside a send. A test-only `Sealed` that opened anywhere
would be a second way to open one, and an adapter test passing on it proves nothing about the opening production does.
