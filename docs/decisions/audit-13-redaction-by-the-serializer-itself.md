---
status: built
release: 0.0.1-alpha.1
from: an audit
---

# The thirteenth independent audit's findings

Redaction done by the serializer itself (a contract modifier writes each marked member as its marker, wherever the
serializer goes: nullable values, interfaces, fallback types); a job's secrets found in the value as well as its type;
LEVEE104 follows named collections and inherited interface members; a bare timeout isn't the store's; MCP's identity
lookup failing is a problem; the tested role holds no `TEMP`.

**Why:** Redaction stops chasing the serializer's shapes one by one: it's the serializer's own pass.
