---
status: built
release: 0.24.1
from: a consumer
supersedes: invite-only-sign-in
---

# A staff grant admits a new account under invite-only

Built: under `o.SignIn.InviteOnly()`, where the app declares staff (`o.Staff()`), a first sign-in makes an account for the
address it just proved where a live staff grant would match it (an address's grant no one has taken, or an email at a
domain's), as it does where a pending invitation names it. Admission only reads the grant; it's matched once the account
exists, as anyone's is, so a new account's first token is a person's until the sign-in decision or the staff pages match it
([Invite-only](../sign-in.md#invite-only)).

**Why:** 0.24.0 admitted by invitation alone, so a staff member whose account didn't exist yet was refused: a domain's
grant, which exists so staff needn't be named one by one, admitted no one new, and an app signing in by Google alone left
even a persona the Tool made with no way in (no code to reach it, and a provider's address is never matched to an account).
A staff grant is the platform's own write naming the address or the domain, so it admits as an invitation does. 0.24.0
declined it because a match records the grant against a subject that doesn't exist yet; admission needs only to read it.
