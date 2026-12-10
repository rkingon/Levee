---
bump: patch
---

## Levee.Oxbow
- **A delivery whose write duplicates a unique key is retried once, then refused `conflict`:** a lost race resolves on that
  fresh run, so a duplicate there is the write's own, where every attempt was spent and the delivery ended
  `inbound.attempts_spent`, its code hidden. A race still lost on the last attempt ends refused with its code, too
  ([decision](docs/decisions/a-delivery-that-lost-a-race-is-retried.md)).

## Levee.EntityFrameworkCore
- **A child polled per row is read as the model maps it, its key, name and age alike:** a key kept as `timestamptz` with a
  `where` threw an `InvalidCastException` on every poll of the source's fan-out, and a name kept through a converter was
  listed and polled as its stored text.
