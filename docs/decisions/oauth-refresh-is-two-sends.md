---
status: held
release: 0.0.1-alpha.6.1
from: a consumer
---

# An OAuth token refreshed on a 401 and sent again, recorded as one billed send

Held: two sends, each recorded. The first is answered 401 and Levee, having had its token again (through the token
endpoint's own typed client), sends once more. Each is a
request the vendor received, and the record is of sends, not of charges: a vendor that bills no unauthenticated request
is reconciled by `BilledSend.Status`, as any send it doesn't bill is. Levee makes both sends now: the token, its cache
and its refresh are [Levee's](provider-oauth-is-levees.md), which superseded this decision's "the adapter's, behind a port
of its own".

**Why:** Levee refuses a handler handing one attempt to the wire twice because each hand-off may be a charge the record
wouldn't show; a refresh inside the send would be exactly that. Folding the refresh into one record would hide a request
the vendor received, which is what reconciliation needs to see.
