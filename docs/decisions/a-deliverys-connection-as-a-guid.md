---
status: held
release: 0.12.0
from: a consumer
---

# A delivery's connection as a Guid, as a poll's and a caller's are

Held: `InboundDelivery.Connection` stays the text the route named, beside `InboundPoll.Connection`,
`ConnectionInScope.Connection` and `ConnectionUnderParent.Connection`, which are the root's key as a `Guid`. A hook doesn't
parse it: what it sends names no connection, and the handler takes its caller's
(`context.PrincipalAs<ConnectionInScope>().Connection`), the one the delivery came for
([You write](../inbound.md#you-write)).

**Why:** a source connected from settings (`o.Connect`) names its connection by whatever text its route carries, no root's
key, and `InboundDelivery` is shipped public API whose connection is that text, as every 0.11.0 delivery, namespace and job
keeps it ([one source over several root types](one-source-over-several-root-types.md)). A connection a hook passed on would
be one nothing ties to its caller anyway: the database holds the write to the connection's scope, not a row's reference to
the connection, which a foreign key finds in any tenant's.
