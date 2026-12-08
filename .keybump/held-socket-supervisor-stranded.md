---
bump: patch
---

## Levee
- **A node that dies mid-supervision no longer holds up its held sockets' replacement:** a held source's supervisor is
  unique within a lease, not for as long as one runs. A supervisor stranded `running` by its node's death blocked every
  later one until Oxbow rescued it (an hour by default), so a dead holder's connection waited that long to be held again,
  not a lease.

## Repository
- **`HeldSocketTests`' killed holder dies mid-supervision every run:** its supervisor is held waiting on the source's lock
  as its node is cut, so the replacement is proved with a supervisor left running, which CI hit only now and then.
