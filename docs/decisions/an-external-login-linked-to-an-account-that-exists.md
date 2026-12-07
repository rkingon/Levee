---
status: built
release: 0.9.0
from: the maintainer
---

# A person who signed up by a code, then tries an external provider, and gets a second account

Built: a login no account holds makes nothing on the spot. The page asks whether the person is new (an account of the login's
own, or the guest on the browser becoming one with it) or has an account. Then they sign into it as they always do (a passkey, a
code to its confirmed address, a password, a login it already has) and confirm, on the next page, "Add <the provider>
(<the provider's name for them>) to this account?". The login waits in a short-lived cookie of that browser, bound to the
account and to the very sign-in that proved it, so it's never added silently: on a shared browser, whoever signs in next is
asked, and their no, or any other sign-in or sign-out, ends it. A person signed in within ten minutes adds and removes logins
on the Logins page, never the last way in that still works. The address a provider names is still never matched (to an
account: [an invitation may match one a trusted provider vouches for](a-providers-vouched-email-matches-an-invitation.md)).

**Why:** only a code confirms an address, so matching a provider's email would let that provider decide who owns an account,
and every app either made a duplicate or wrote that match. Proving the account by signing into it is the one proof Levee
already trusts. The explicit confirmation is what keeps a login someone else started on the same browser out of the next
person's account.
