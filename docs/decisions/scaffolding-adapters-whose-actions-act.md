---
status: open
release: 0.8.0
from: the maintainer
---

# Scaffolding an adapter whose actions act at the vendor

Slotted into 0.9.0: `generate adapter --acts` writes a keyed or idempotent action too, its test entering
`AdapterOperation.Enter()` (`Levee.Testing`), which runs the adapter as an External operation's would with no pipeline.
Until then `generate adapter` scaffolds reads (`--acts reads`), and an action that acts is declared by hand.

**Why:** An `Acts.Idempotently` or `Acts.ByKey` action is sent only from an External operation's handler, and a test of
the adapter alone runs in none, so its test needs the pipeline (a unit of work on Postgres) or a way to run an adapter
as an External operation without it, which `AdapterOperation.Enter()` now is. Raised by [the adapter scaffold](vendor-adapter-scaffolded.md).
