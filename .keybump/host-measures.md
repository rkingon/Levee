---
bump: minor
---

## Upgrading
- **`levee.operation.duration` gains `levee.entry`, and `levee.read_cache` on a `[Cached]` read** (with
  `levee.handler.ran` on a miss): a dashboard or alert that matches its series by an exact tag set splits by them; one that
  sums over them reads what it did.

## Levee
- **What an operator watches, on Levee's meter:** `levee.operation.duration` by how each call came (`levee.entry`: a
  job's calls and their failures apart from a request's) and a kept read's `hit` or `miss`; `levee.quota.calls`, each
  take of a quota (`counted`, `exceeded`, `uncounted`, `failed`); `levee.read_cache.writes`, what the store took of each
  fill. Every tag a name the app declares or one of a fixed set, never a tenant, caller, key or input.

## Levee.Http
- **`levee.billed.sends`:** each billed send's end by provider, action, outcome and whether the vendor may have received
  it, never its connection or origin.

## Docs
- **[Telemetry](docs/telemetry.md#what-an-operator-watches):** what an operator watches, beside a Host's readiness: each
  measure, its tags and what it says, Oxbow's queue metrics for jobs waiting.
