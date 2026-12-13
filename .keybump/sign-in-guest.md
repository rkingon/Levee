---
bump: patch
---

## Upgrading
- **A sign-in carrying a guest is asked the app's decision (`Decides`) for its client before the guest is merged:** a
  decision that admits only members now refuses a first-time person who carries a guest, the guest and its work kept,
  as a web's merge already did. Admit a first-time person where the guest's work should become theirs.
- **A guest's external sign-in merges it into the login's own account:** `Guests(...)`'s operation is sent with a
  `Member` that isn't the guest's `Partition`, where it was promoted in place; a handler that moves the work to the member
  already takes both.

## Levee.Identity
- **A guest kept when its sign-in is refused:** its work moves last, once the account's provisioning has committed,
  Identity's checks pass and the app's decision admits the person to the client the sign-in goes back to; a refused or
  failed sign-in leaves the guest's cookie, tokens and work as they were
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)).
- **A return address held to what the browser reads as this site's:** a control character (a tab, a newline), `/\` or
  `~/` goes home, `/`, where the external login's confirmation answered 500
  ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).
