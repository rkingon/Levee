---
bump: patch
---

## Levee.Webhooks
- **A delivery the app's `Deliver(due => ...)` throws on is an attempt never sent:** recorded as `webhooks.unsent`,
  counted toward `Attempts` (never toward turning its endpoint off), its exception logged, and the run goes on to the next
  delivery due. It used to end the run and be claimed again after its lease, forever, with no attempt counted.
