---
status: open
release: 0.0.1-alpha.6.7
from: a consumer
---

# A vendor's connection held open, by one node at a time

Open: a socket a vendor pushes over (Slack's Socket Mode, Discord's gateway), held for each of the app's connections by
one node, handed over as nodes stop, into the same inbox. The likely shape is a job per connection holding the socket
for a bounded time, started again by a supervisor, its acceptance into the inbox fenced so a superseded holder's is
refused and never acknowledged.

**Why:** not yet, with no consumer that needs it now. The vendors differ in what a handover can promise (Slack's
temporary URL and per-envelope acknowledgement, Discord's resume by sequence that can be lost), so the shape waits for a
concrete one rather than promising a seamless handover none of them gives.
