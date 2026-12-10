---
status: held
release: 0.12.1
from: a trial
---

# Several webs registered by the Tool

Held for 0.13: [the Tool, whole](../postgres.md#the-tool-whole) registers one web as a client of the Host
(`Identity:Web:ClientId`, `Levee:Webs:Site`). An app whose people sign in to two webs, or whose staff have a web of their own,
registers each with `WebClientAsync`, keyed as it likes; no page shows the keys `dotnet levee dev` gives each
(`Levee:Webs:<Web>`) read for several.

**Why:** the docs' Tool is compiled against one web; showing several is a change to it and to what `dev` hands the Tool.
