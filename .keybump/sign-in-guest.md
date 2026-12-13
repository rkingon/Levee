---
bump: patch
---

## Upgrading
- **A sign-in carrying a guest is asked the app's decision (`Decides`) for its client before the guest is merged:** a
  decision that admits only members now refuses a first-time person who carries a guest, the guest and its work kept,
  as a web's merge already did. Admit a first-time person where the guest's work should become theirs.
- **A guest is merged into an account of its own, never promoted in place:** a guest signing up, by a password, a
  passkey, a code or an external login, gets the account that sign-up makes and `Guests(...)`'s operation is sent with a
  `Member` that isn't the guest's `Partition`, where the guest's subject became the person's; a handler that moves the
  work to the member already takes both. A promotion an earlier release decided in place, finished by this one, still
  names the guest as both.
- **Through a rolling deploy:** a code's flow this release began isn't read by an earlier replica, so a code sent again
  there starts over, and a password registration sent again there is made of its address alone; an earlier replica
  finishing a promotion it decided in place can still end the sessions of the person it became, as it could before.

## Levee.Identity
- **A guest kept when its sign-in is refused:** its work moves last, once the account's provisioning has committed,
  Identity's checks pass and the app's decision admits the person to the client the sign-in goes back to; a refused or
  failed sign-in leaves the guest's cookie, tokens and work as they were, nothing attached to it and nothing decided
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)).
- **A return address held to what the browser reads as this site's:** a control character (a tab, a newline), `/\` or
  `~/` goes home, `/`, where the external login's confirmation answered 500
  ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).
