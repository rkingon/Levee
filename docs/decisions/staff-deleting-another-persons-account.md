---
status: open
release: 0.37.0
from: the maintainer
---

# Staff deleting another person's account

Open: `ICallerAccount.EndAsync` ends the account of the person sending the write, judged from their own token; staff, a
key, a client or a job asking for someone else's is refused `account.person_only`. Asked for: the platform's staff ending a
person's account for them (a request by email, a court order, an account abandoned).

**Why:** not yet. The account is derived from the evidence the caller's token is, because a subject passed in is one
anyone could name; a staff ending needs its own evidence (who asked, what was checked) and its own answer to the last-owner
refusal the person answers themselves, by handing their other tenants on. Meanwhile staff ask the person to delete it from
their own account.
