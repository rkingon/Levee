---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# An OAuth token refreshed on a 401 and sent again, recorded as one billed send

Partly superseded by [A vendor's OAuth 2.0 client-credentials token (exchanged, cached, had again on a 401) written by every app](provider-client-credentials.md):
what remains is that a 401's retry is two sends, each recorded, now for every token Levee has again: a client-credentials
token's and, since 0.11.0, an authorization-code grant's refresh ([a user's consent exchanged](a-users-consent-exchanged-and-its-grant-kept.md)).

Held: two sends, each recorded. The first is answered 401, and the token is had again and the request sent once more.
Each is a request the vendor received, and the record is of sends, not of charges: a vendor that bills no
unauthenticated request is reconciled by `BilledSend.Status`, as any send it doesn't bill is. Levee makes both sends for
a client-credentials token, its cache and its exchange [Levee's](provider-client-credentials.md), and for a user's
consent, its grant refreshed by one node at a time and the send after a 401 one more under the same consent or none
([a user's consent exchanged](a-users-consent-exchanged-and-its-grant-kept.md)); neither is the adapter's any more.

**Why:** Levee refuses a handler handing one attempt to the wire twice because each hand-off may be a charge the record
wouldn't show; a refresh inside the send would be exactly that. Folding the refresh into one record would hide a request
the vendor received, which is what reconciliation needs to see.
