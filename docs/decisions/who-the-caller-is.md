---
status: held
release: next
from: a trial
---

# An operation that answers who the caller is: their subject, and whether they're a guest

Held: none of Levee's. A web reads its cookie's user (`sub`, and whether it signed in as a guest or a person); a client with
no web asks the app's own unscoped read, answering from `context.Principal`.

**Why:** the trial's `account.me` answered two needs. Its subject was for an owner to grant by, and invitations by address
replace that. Whether it's a guest is the web's to know from its own sign-in, which carries the caller's kind. What's left
is one line of the app's, granted to the kinds it chooses.
