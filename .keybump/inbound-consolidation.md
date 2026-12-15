---
bump: patch
---

## Upgrading
- **A webhook route the operations' `POST {name}` ties with is refused as the Host starts** (under every group, on a host
  both answer): map it apart, or move `o.Paths.Operations`. A route a segment deeper, in another group, or on hosts the
  operations aren't is unaffected ([one check for every route Levee maps](docs/decisions/one-check-for-every-route-levee-maps.md)).

## Levee
- **A source asks for a module that provides `IInboundDeliveries`, not one named `inbound`.**

## Levee.Oxbow
- **Levee's upkeep, the inbox's settling and the webhooks' sending go on the first worked queue no held socket's holders
  occupy;** a process working only holders' queues takes the first of their sources' delivery queues.

## Levee.Inbound
- **A held root's page, socket envelope and credential are kept only under the holder its table is held by as they're
  kept:** a holder moved to another column since the root was proven keeps nothing.
