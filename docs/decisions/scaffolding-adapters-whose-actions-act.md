---
status: built
release: 0.9.0
from: the maintainer
---

# Scaffolding an adapter whose actions act at the vendor

Built: `generate adapter --acts idempotently|bykey|once` writes each port method as an action of that kind. A keyed or
once action takes the send id its port's method marks `[SendId]`, marked on its own parameter and passed on as handed
(LEVEE130), and a port method that marks none is refused, its fix showing the mark. A once action has its landed read
scaffolded beside it, answering `Landing<T>`. The test sends inside `AdapterOperation.Enter()` (`Levee.Testing`), which
runs the adapter as an External operation's handler would with no pipeline, under a send id of its own; a once action's
markers are kept by `AddLeveeOnceRecorder()`, and its test answers each status the landed read takes (LEVEE127).

**Why:** An `Acts.Idempotently` or `Acts.ByKey` action is sent only from an External operation's handler, and a test of
the adapter alone runs in none, so its test needs the pipeline (a unit of work on Postgres) or a way to run an adapter
as an External operation without it, which `AdapterOperation.Enter()` is. Raised by [the adapter scaffold](vendor-adapter-scaffolded.md).
