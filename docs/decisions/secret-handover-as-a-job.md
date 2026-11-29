---
status: held
release: 0.0.1-alpha.1
from: app-b
---

# Hand a secret to a vendor before the operation commits

Enqueue the handover as a job.

**Why:** Jobs commit with their operation (Oxbow in the unit of work): a rolled-back operation hands nothing over, with
no compensation to write.
