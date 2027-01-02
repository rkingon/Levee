---
status: open
release: 0.37.0
from: the maintainer
---

# A grace period before an account ends

Open: an account ends in the commit of the person's own write. Asked for: a deletion asked for now and carried out days
later, cancelled if the person signs in meanwhile.

**Why:** not yet, and an app can't build it on what's there: the ending is the person's own call with their own token, so a
job or a process run later for them is refused `account.person_only`. What an app can do is ask the person to confirm first,
since nothing undoes the write.
