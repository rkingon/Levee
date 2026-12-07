---
status: built
release: 0.0.1-alpha.6.11
from: a consumer
---

# A webhook's delivery verified and bound from a connection Levee keeps sealed

Built: `o.ConnectFrom<TRoot, TKey>(keys, secret, text, where, account)`. A vendor's webhook key is a `[Credential]` record of
its own on the connection's root, sealed like its API key, in two slots while a rotation overlaps. Levee reads the root by
the route's key in a read-only transaction of its own, as the platform, proves the root's table is isolated as one of its
installers isolates one, binds the delivery where that isolation puts the row (`InScope` its owner, `UnderParent` its
owner, or `Platform`), makes its caller (`ConnectionInScope`, `ConnectionUnderParent`, or the system, each named for the
source and the row), and opens the keys there, as a delivery is accepted, only their bytes reaching the source's
`Verify`. The namespace is the row and its owner, so moving the root changes it. A key the ring can't reach is 503; one that
won't open under its own row, no key, a row `where` leaves out or no row is 401, nothing kept. LEVEE126 refuses a `Connect`
that reaches Data Protection itself. A root isolated by partition binds the partition, any of its scopes, since 0.10.0:
[a partition's connection writing into its subscopes](a-partitions-connection-writing-into-its-subscopes.md).

**Why:** a consumer's CMS webhook (the platform's account) and its SMS vendors' (an organization's, a project's) each had
a hand-written lookup of the connection's secret that bypassed the seal, beside the sealed API key on the same row. The
lookup is what every app writes, and the binding's rule (a new namespace when the owner changes) is one Levee can hold once
it reads the owner from the table's own isolation.

Not taken:
- **The webhook key a member of the API key's record:** vendors rotate signing secrets apart from API keys; two records on
  one root move together when the root does, which is what rotating "with the root" needs.
- **One record holding the current and the previous key:** the aggregate can't read its own sealed value, so it can't move
  the current key into the previous; and re-sealing a value moved between columns would weaken what a seal is bound to.
  Two slots of one record, the newest written each time, need neither.
- **Loading the root under its own isolation:** the route names its key, not its owner, so the owner is what the read
  finds; the read is the platform's, read-only, and the binding is proven from the table's policies.
- **Levee verifying the signature itself:** vendors sign in ways Levee can't enumerate (an Ed25519 key, a vendor's own
  header); the source's `Verify` is trusted with the key's bytes, as a provider's handlers are with what's on the wire.
- **A check for a plaintext copy of the key:** nothing Levee sees links a column or a setting to a source. LEVEE126 holds
  the shape that opens one by hand in `Connect`.
- **A secret referenced in a vault:** [held](a-secret-referenced-in-a-vault.md).
