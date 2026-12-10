---
bump: patch
---

## Levee.Testing
- **`InboundCallers.InScope(...)` and `UnderParent(...)` say what their `table` is:** the root's table as the database names
  it, schema first (`public.tenant_connections`), never the entity's name.

## Docs
- **[A vendor's deliveries](docs/inbound.md#you-write):** what a hook sends names no connection; its handler takes the
  caller's (`context.PrincipalAs<ConnectionInScope>().Connection`), since a foreign key finds any tenant's connection, and
  `InboundDelivery.Connection` stays text ([decision](docs/decisions/a-deliverys-connection-as-a-guid.md)).
- **[A status by its age](docs/inbound.md#a-status-by-its-age):** the item keeps the latest status by the vendor's own time
  or sequence on each, not a fixed ranking, so a carrier's failed, then delivered, ends delivered.
- **[Per child](docs/inbound.md#per-child):** a connection polled per two kinds of child (its numbers, its sent messages) is
  two sources over the one root, each `PollFrom` with its own `PolledPer`.
- **[Vendor calls](docs/providers.md#every-action-is-sent-again):** an idempotency key is a string, so a `Guid` part is
  interpolated, `.WithIdempotencyKey($"{orderId}")`.
