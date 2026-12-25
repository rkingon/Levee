---
status: open
release: 0.23.0
from: the maintainer
---

# A quota on usage (tokens per tenant per day)

Open: a limit on what a tenant uses of a meter in a window, refusing the call that would pass it, as `[Quota]` limits calls.
The reports `IUsage` records are what it would count ([Usage an adapter meters](../providers.md#usage-an-adapter-meters)).

**Why:** usage is known only after the vendor counted it, so a limit refuses the next call, never the one that crossed it,
and a long step's report lands minutes after its call began; how a quota reserves ahead of a call whose cost isn't known,
and where it's counted (a recorded meter's rows, or a counter beside them), isn't settled.
