---
status: built
release: 0.15.0
from: the maintainer
---

# A change to how an account signs in keeps the browser that made it

Built: removing a login on the Logins page or a passkey on the Passkeys page, and setting, resetting or changing the
password on the Password page, move the account's security stamp, which ends every other sign-in of the account (another
browser's provider cookie fails its next check, a refresh token issued before is refused when it's next exchanged), and
write the browser's own cookie again: the same sign-in (its `sid`, when and how it was proved, its lifetime) and every
claim it carried, the stamp alone new. The change is made over the account as it's read again, and Identity writes it
only over that same row (its concurrency stamp), so a stamp another browser moves meanwhile refuses it: nothing changes,
and the page is shown again, as an expired form is. A password's change holds no lock while it's made, since its
validators may need a connection of their own; a login's or passkey's removal holds the account's lock while it counts
the ways in that remain. A sign-in found ended (signed out in another tab) is never written back. Removing a login or
passkey the account no longer holds moves nothing and writes nothing.

**Why:** the provider's cookie is checked against the stamp on every page since the check writes no cookie, so a stamp
the person moved themselves signed out the very browser that moved it, at its next page. Writing the cookie again is the
one way to keep it; a write is blind to what the browser holds when its answer arrives, so it's held to the sign-in that
made the change, never one found ended or one whose stamp moved under it. Identity moves no stamp for a passkey taken
off, so Levee moves it: a passkey removed is a credential the person no longer trusts, as a login is, and a browser
signed in with it is ended with the rest. A sign-in or sign-out another tab makes while the answer is on its way is
still written over, as any sign-in's own answer is; keeping the sign-in on the server instead (its `sid` carried to the
new stamp, nothing written) is the way past that, and isn't built.
