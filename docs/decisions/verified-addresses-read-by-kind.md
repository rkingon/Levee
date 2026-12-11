---
status: open
release: next
from: a consumer
---

# A caller's verified addresses read by kind, and who holds an address found

Open, slotted into [0.13.0](../roadmap.md#0130): on Levee.Identity, an operation reads its caller's verified addresses,
each typed (an email or a phone number) and saying how it's verified: confirmed by a code to the account, or vouched for by
a provider the app trusts (`EmailVouchedBy`), which two accounts may share. An internal read of the platform's finds the
one person who holds an address confirmed, in the form sign-in keeps it: never a caller's to send, and never by a vouched
address.

**Why:** a profile's phone, a vendor's check of a number the person already proved, and a suppression keyed by an address
each need the address sign-in verified, and on Levee.Identity only Levee can ask for it, so an app keeps a copy that
drifts from what sign-in holds (an app on another provider already reads its own principal's, `AddLeveeVerifiedAddresses`).
Levee requires no channel: an app declaring only passkeys or email codes has no phone to read.
