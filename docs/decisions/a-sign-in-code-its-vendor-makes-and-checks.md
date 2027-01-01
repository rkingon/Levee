---
status: built
release: 0.35.0
from: the maintainer
---

# A sign-in code its vendor makes and checks

Built: `EmailCodes(ask => new <YourSend>(...), tried => new <YourCheck>(...))` and `SmsCodes(...)`, beside
[the codes Levee makes](one-time-codes.md), for a verification service such as Twilio Verify or one of the app's own. The
first operation has the vendor send a code and answers the vendor's reference to it (`IOperation<string>`); the second
asks the vendor about that exact reference and what the person typed, and answers `SignInCodeVerdict`: `Right`, `Wrong` or
`Expired`. Levee keeps the reference where its own code's HMAC would be, and everything around the code stays Levee's, on the
provider's pages and at a first-party client's steps alike: the hour's caps, ten minutes, five tries, single use, lockout,
the browser it's redeemed in, a second factor bound to the account its password proved, and the address's route, asked
again once the vendor says right. A try is counted before the vendor is asked, no connection of sign-in's held while it
answers; only `Wrong` counts towards the account's lockout. A check that fails, a code never sent and an expired one are all
answered as a wrong one is, and logged for the operator.

A vendor may answer a reference it already gave, a code sent again while the last is pending. It goes to the newest
challenge for the address, taken off any other. The digits are then the earlier ones, sent again and honored ten minutes
from the later send; an adapter that wants new ones cancels the pending verification first.

**Why:** the send alone was the app's, so a service that won't say its code had no way in: only Levee could judge one.
Two operations hold it to what the delivery already was, the app's own, audited, reached through its port, with no vendor
of Levee's. Binding a repeated reference to the first browser would let a stranger who asks for a number's code lock its
holder out for as long as the vendor holds it, and guessing at it is no easier than at a code of Levee's. The app redeeming
a code itself, and telling Levee who signed in, would leave each app to write the caps, the lockout and the uniform answers
again.
