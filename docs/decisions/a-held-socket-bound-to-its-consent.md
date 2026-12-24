---
status: open
release: 0.22.0
from: a trial
---

# A held socket bound to its consent

Open: a poll's cursor is bound to its root's grant and consent, and kept while the root is out of its source's `where`
([its decision](a-poll-cursor-bound-to-its-consent.md)); a held socket's claim and the cursor its envelopes commit
(`levee_inbound_socket`) aren't. Its claim is swept when its root leaves the filter, as before, and a socket held across a
reconnect keeps the cursor it committed. Asked for: the same binding for a held socket, its claim and cursor kept through
the filter and started afresh under a new consent.

**Why:** not in 0.22, because a socket's claim is a live hold, not a cursor read per poll: binding it means its take, its
renewals and the credential its holder opens the socket with each answering to the consent the claim was taken under, and
its supervisor's sweep keeping a claim whose root left the filter while it stops holding it. That's a change to the
holder's lifecycle of its own, with its own failures to name. No app holding a socket under an OAuth grant has asked yet;
an app polling under one has it now.
