---
status: held
release: 0.8.0
from: a consumer
---

# A vendor's connection held open, by one node at a time

Superseded by [a vendor's socket held for a term](a-vendors-socket-held-for-a-term.md): built in 0.11.0.

Held: a socket a vendor pushes over (Slack's Socket Mode, Discord's gateway) is the app's own hosted service, sending
each envelope through the dispatcher as the connection. Reopened by an app that needs one: the likely shape is a job per
connection holding the socket for a bounded time, started again by a supervisor, into the same inbox, its acceptance
fenced so a superseded holder's is refused and never acknowledged.

**Why:** not yet, with no consumer that needs it now. The vendors differ in what a handover can promise (Slack's
temporary URL and per-envelope acknowledgement, Discord's resume by sequence that can be lost), so the shape waits for a
concrete one rather than promising a seamless handover none of them gives. Reopened by app-a, whose listeners need it;
built in 0.11.0: [its decision](a-vendors-socket-held-for-a-term.md).
