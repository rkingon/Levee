---
status: open
release: next
from: a trial
---

# Third-party clients taken with fewer pieces

Not yet; for 0.18. Taking third-party clients is four pieces in three projects: the issuer and `o.ThirdPartyClients()`,
the resource's mark, the token's `[SignedIn(Caller.Delegate)]` record, and each word's `AccessWord` line ([third-party
clients](../sign-in.md#third-party-clients)). A partition's name and the app's consent page are optional and have
defaults (the key, Levee's page), which 0.17.1 documents as such. A default of Levee's for the rest (the issuer read
from `Identity:Issuer`, a delegate record where the app has the conventional one) is a new shape, and a fix release
ships none.

The record and the line stay the app's, refused when missing as they are now: the record is which principal a token
makes, and what the access policy lets it do, and the line is what the member is told they're granting. Levee can't
write either for the app.

**Why:** a trial counted six pieces across four projects for "let a connector in"; two of them were optional, and of the
rest, the ones Levee could default are configuration, not decisions.
