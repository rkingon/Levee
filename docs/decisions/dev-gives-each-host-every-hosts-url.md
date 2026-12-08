---
status: open
release: next
from: a consumer
---

# `dotnet levee dev` giving each Host every Host's URL

Open, slotted into [0.11.0](../roadmap.md#0110): each Host and the Tool get every Host's URL as `Levee:Hosts:<Host>`,
beside every web's (`Levee:Webs:<Web>`).

**Why:** 0.10 gave each Host every web's URL; a Host that calls another Host still configured its URL by hand.
