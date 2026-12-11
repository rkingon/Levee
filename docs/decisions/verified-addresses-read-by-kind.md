---
status: open
release: next
from: a consumer
---

# A caller's verified addresses read by kind, and who holds an address found

Open, slotted into [0.13.0](../roadmap.md#0130): `IVerifiedAddresses` answers each address typed (an email or a phone
number), so a read of the caller's own reads the kind it needs without guessing from the text; an operation reads its
caller's, as Levee does, only of a channel the app declares. An internal read of the platform's finds the person who
holds an address, confirmed, in the form sign-in keeps it: never a caller's to send, and none at all for a channel the
app doesn't declare.

**Why:** a profile's phone, a vendor's check of a number the person already proved, and a suppression keyed by an address
each need the address sign-in verified, and Levee alone could ask for it; every app that wants one stores a copy of its
own, which drifts from what sign-in holds. Levee requires no channel: an app declaring only passkeys or email codes has no
phone to read.
