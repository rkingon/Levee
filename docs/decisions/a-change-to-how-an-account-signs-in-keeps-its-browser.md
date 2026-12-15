---
status: built
release: next
from: the maintainer
---

# A change to how an account signs in keeps the browser that made it

Built: removing a login on the Logins page, and setting, resetting or changing the password on the Password page, move the
account's security stamp, which ends every other sign-in of the account (another browser's provider cookie fails its next
check, a refresh token issued before is refused at its next exchange), and write the browser's own cookie again: the same
sign-in (its `sid`, when and how it was proved, its lifetime) and every claim it carried, the stamp alone new. The change is
made under the account's row lock while its stamp is still the one the request's cookie carried; one another browser
outdated meanwhile changes nothing and is answered with its page again, as an expired form is. A sign-in that ended
meanwhile (signed out in another tab) is never written back. Removing a passkey moves no stamp, as Identity has it, and
writes nothing; nor does removing a login the account no longer holds.

**Why:** the provider's cookie is checked against the stamp on every page since the check writes no cookie, so a stamp
the person moved themselves signed out the very browser that moved it, at its next page. Writing the cookie again is the
one way to keep it; a write is blind to what the browser holds when its answer arrives, so it's held to the sign-in that
made the change, never one that ended or one whose stamp moved under it. A sign-in another tab makes while the change is
on its way is still written over, as any sign-in's own answer is; keeping the sign-in on the server instead (its `sid`
carried to the new stamp, nothing written) is the way past that, and isn't built.
