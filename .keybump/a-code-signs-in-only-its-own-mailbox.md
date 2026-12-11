---
bump: major
---

## Upgrading
- **Every replica of a web that answers the sign-in's callback runs this release before the web calls
  `SignInAsGuestAsync`, as every Identity Host does:** an earlier replica's callback has no merge, so a person signing in
  there has their cookie written over the guest the web made, and the guest's work goes with it
  ([Sign-in](docs/sign-in.md#guests)).

## Levee.Identity
- **A code signs only into the account holding the mailbox it was sent to:** an account holding an email spelled otherwise
  that Identity normalizes alike (`ς` and `σ`, which a mail server delivers apart) is no one's to sign into by a code to the
  other spelling, whether found as the code was asked for or by its claim, so no guest is merged into it either. Until the
  code proves the mailbox it answers as an address with no account; once it has, the page says the address can't sign in
  here and links back to signing in. An email in another case is one mailbox ([Sign-in](docs/sign-in.md#one-time-codes)).
- **`IAddressHolders.HolderAsync` answers no one for such a spelling**, as sign-in signs no one into it
  ([Security](docs/security.md#who-holds-an-address)).

## Levee.Web
- **A sign-in begun with no guest writes nothing over one the web made before it came back:** another tab's guest, or a
  lapsed guest's merge still to finish, is kept, and the failure page's try is a sign-in that carries it; the provider's
  session the person already had isn't ended. A guest's link taken again over the guest it began on still replaces it
  ([Sign-in](docs/sign-in.md#guests)).
