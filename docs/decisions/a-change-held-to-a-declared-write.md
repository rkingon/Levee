---
status: built
release: 0.17.0
from: an audit
---

# A port's change held to a declared write, not a writable transaction

Built: every port whose change of the app's data says `Effects.Write` in its fix holds the operation to that declaration,
asked of the running context as one predicate (`OperationContext.DeclaresWrite`): `IWebhooks`' endpoint changes and
replay, `IPlans`' writes, `IApiKeys`, `IRegisteredClients`, `IStaff`, `IInvitations` (in a partition, at a parent named by
the platform, and a person's decline), `IMemberships` (in a partition, at a named parent, and founding one),
`IPartitionClaims.ClaimAsync`, `IConsents.RevokeAsync`, `IChangeSignals.RaiseAsync`, `IInboundDeliveries.ReplayAsync`,
and `IJobs`' start, enqueue and cancel, an insert through Oxbow's client included. An operation declaring
`Effects.External` alone is refused there with the fix, as a read is; each port's own checks (its handler, its caller, its
scope, its holder) stand as they were. Levee's own bookkeeping of what an External operation sends is untouched, and the
webhook delivery operation stays `Effects.External` alone. A read's enqueue is still refused by its read-only transaction, answered
`effects.undeclared`.

**Why:** an External-only operation runs a writable transaction, and the ports asked that (`Scope.ReadOnly`) where their
contract is the declaration. So an otherwise authorized vendor call could change subscriptions, a plan, a key or a
membership its declaration says it never writes: what the catalog publishes of an operation, and what a reviewer reads of
it, said less than it did, against the delivery shape of sending without writing.

**Not taken:** keeping `Scope.ReadOnly` and running External operations read-only (what Levee keeps of their sends, a
keyed answer among it, is written there); a public `OperationDescriptor.Writes` (nothing an app writes against needs it); a LEVEE rule (whether a call
reaches a port from an External-only handler isn't visible to the build across dependencies).
