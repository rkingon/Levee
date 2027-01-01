---
status: built
release: 0.8.0
from: the maintainer
---

# A sign-in code by email or text message

Built: `EmailCodes(code => new <YourSend>(code.Address, code.Code))` and `SmsCodes(...)`. A code is six random digits,
single use, honored ten minutes, the newest the only one live, five tries each, a wrong one counted towards the account's
lockout, and a few sent an hour per address and per client address on every replica. It's kept as an HMAC under a key of
its own the key ring protects, in `identity.levee_sign_in_codes`, which the provider's sweep empties as its hour passes.
It's delivered by the app's own internal operation, sent by Levee as the system: the code in a `[Secret]` member alone
(held at start and on each send), the vendor reached through the app's port, never one Levee picks. An operation not in
the catalog, not internal, unhandled or of the wrong scope refuses the Host's start. The page answers the same for a known
address, an unknown one, one out of codes and a failed send. A code [its vendor makes and
checks](a-sign-in-code-its-vendor-makes-and-checks.md) is declared on the same methods.

**Why:** Identity's own email and phone token providers derive a code from the account's security stamp: it isn't single
use, and spending one by moving the stamp would end every session the account holds. A sender the Host implemented could
reach no adapter of the app's, and nothing would audit it, so the send is an operation like any other.
