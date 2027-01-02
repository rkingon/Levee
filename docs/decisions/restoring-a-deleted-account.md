---
status: open
release: 0.37.0
from: the maintainer
---

# Restoring a deleted account

Open: a person's account deleted (`ICallerAccount.EndAsync`), and a tenant ended with it (`IMemberships.EndAsync`), never
comes back: the tenant's key is refused for good (`scope.ended`), the account's sign-in is erased after the commit, and a
sign-up at the same address is a new subject. Asked for: undoing a deletion within some time of it.

**Why:** not yet. What makes the ending hold is that nothing reads the ended key or subject again; a restore would reopen
each of those, the identity provider's erased rows included. An app that needs a way back keeps the account open and hides
it, and deletes it once that time has passed, from the person's own write.
