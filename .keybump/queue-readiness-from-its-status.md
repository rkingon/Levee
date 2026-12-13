---
bump: patch
---

## Upgrading
- **Oxbow 1.1.0:** `Levee.Oxbow` and `Levee.Testing` take it; an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or
  `Oxbow.DataProtection` (an inbound source's sealed args, [Inbound](docs/inbound.md)) pins 1.1.0.
- **The queue's readiness answers Unhealthy until this process's producers are fetching, and from the moment the Host
  starts stopping:** a rollout waits for a new replica's queue as it waits for its roles, and a stopping replica leaves
  rotation as it stops.

## Levee.Oxbow
- **The queue's readiness judged from Oxbow's own status** (`IOxbowProcessor`): a producer of this process stopped or
  faulted is Unhealthy at once, even while another replica keeps the queue's row fresh, the fault carried on the
  check's result; the queue's leader is Degraded while Oxbow finds none holding its lease past a handoff, and a healthy
  follower reads it present ([Oxbow's status](https://github.com/rkingon/Oxbow/blob/main/docs/observability.md#status)). No timing of Oxbow's (its refresh, its lease) is pinned in Levee.

## Docs
- **[A Host's health](docs/deploying.md#a-hosts-health):** the queue's check as Oxbow reports this process's producers
  and its leader.
