---
status: built
release: 0.24.0
from: the maintainer
---

# Invite-only sign-in, and an invitation accepted by the account it's for

Partly superseded by [A staff grant admits a new account under invite-only](a-staff-grant-admits-under-invite-only.md):
a live staff grant admits a first sign-in too. The rest holds: an invitation admits the address it's pending to, the wrong
account is told who it is and nothing is made, and an accept that names its invitation is refused to another account.

Built: `o.SignIn.InviteOnly()` makes an account only for the address a first sign-in just proved where a pending
invitation names it: a code's, as it's redeemed, or the email an external login's provider vouches for (`EmailVouchedBy`),
at its callback. Anyone else is told who they proved they are and that no account was made, and nothing is: the provider's
pages offer "Use another account" (`prompt=select_account`) and, to someone with an account, signing in to add the login;
the app's own pages read `sign_in.uninvited`. An account that exists signs in as it did. The invitation's link carries its
address as the web's `loginHint`, which the provider's authorization, its Login page and an external login's provider are
told (`login_hint`), and its id, which the accepting write names (`IAcceptsInvitation`): accepted by an account that
doesn't hold the invited address, it's refused `invitation.another_address`, the address masked in its message
([Invite-only](../sign-in.md#invite-only)).

**Why:** in a B2B app people arrive by invitation, and the common failure was the wrong account: invited at
`rod@d2.com`, Rod clicks accept, and Google hands back `rod@d1.com`. Before, that made an empty account, which the app's
`Decides` then refused, leaving the person at a page that couldn't say why and an account nothing removes; and someone
already signed in as the other account was answered `scope.uninvited`, as if there were no invitation. A hint lowers the
odds of the wrong pick, but can't rule it out, so the account is made only where what was proved matches what was invited.

Not taken:
- **Merging, or adding the invited address to the account signed in:** two addresses at two organizations can be two
  accounts on purpose. An invitation is accepted by the account that proves its address, and Levee never joins accounts.
- **Refusing a code's send to an uninvited address:** it would tell anyone which addresses are invited. The refusal comes
  once the address is proved, to its owner alone.
- **A parent's invitation named by its accept:** a parent's acceptance is answered as one that names none.
