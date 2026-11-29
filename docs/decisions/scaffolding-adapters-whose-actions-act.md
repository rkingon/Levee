---
status: open
release: 0.0.1-alpha.5
from: the maintainer
---

# Scaffolding an adapter whose actions act at the vendor

Open. Until it's settled, `generate adapter` scaffolds reads (`--acts reads`), and an action that acts is declared by
hand.

**Why:** An `Acts.Idempotently` or `Acts.ByKey` action is sent only from an External operation's handler, and a test of
the adapter alone runs in none, so its test needs the pipeline (a unit of work on Postgres) or a way to run an adapter
as an External operation without it. Raised by [the adapter scaffold](vendor-adapter-scaffolded.md).
