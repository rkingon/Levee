---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# An OAuth token refreshed on a 401 and sent again, recorded as one billed send

Held: two sends, each recorded. The first is answered 401, and the token is had again and the request sent once more.
Each is a request the vendor received, and the record is of sends, not of charges: a vendor that bills no
unauthenticated request is reconciled by `BilledSend.Status`, as any send it doesn't bill is. For a client-credentials
token Levee makes both sends, its cache and its exchange [Levee's](provider-client-credentials.md), which superseded this
decision's "the adapter's, behind a port of its own"; a refresh token's stays the adapter's, its grant
[declined](oauth-authorization-code-and-refresh-token-grants.md), and sends the same two.

**Why:** Levee refuses a handler handing one attempt to the wire twice because each hand-off may be a charge the record
wouldn't show; a refresh inside the send would be exactly that. Folding the refresh into one record would hide a request
the vendor received, which is what reconciliation needs to see.
