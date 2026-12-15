---
bump: minor
---

## Upgrading
- **A guest is moved only by its web's sign-in** ([decision](docs/decisions/a-guest-moved-only-by-its-webs-sign-in.md)):
  the web's merge (`connect/guest/merge`) after its authorization and code exchange. Every other sign-in (the provider's
  own pages, a third party's consent, a device's approval, a native app's) signs the person in as themselves and leaves the
  guest as it was. A device's page asks a guest's cookie to sign in first.
- **Guest links and native handoff are gone:** `LeveeSignIn.GuestLinkPath` (`/_levee/guest/link`) is removed from the
  public API, with the provider's `Identity/Account/Guest`, `GuestReturn` and `GuestHandoff` pages, `GuestReturn.js` and
  `connect/guest/proof`; remove links to them. A native app's guest stays its own: its person signs in through the system
  browser without it. `/_levee/guest?resume=1`, which a web's failure page once linked, is mapped by nothing: Levee has no
  path of its own, so a link to it is answered as any unknown path of the app's. The provider writes no cookie for a guest it starts for a web (`SignInAsGuest`): the web's session holds it.
- **Run `LeveeIdentitySetup.CheckUpgradeAsync(owner, ct)` first in the Tool,** before the app's own migrations: it refuses
  an upgrade this release can't finish (a guest's merge 0.14 decided and didn't finish) while every schema is still the
  running release's, so that release can go on running. A fresh install passes
  ([Deploying](docs/deploying.md#from-014-to-015)).
- **Schema:** migration `GuestMoves` drops `levee_guests.handoff_hash`, `.handoff_client`, `.handoff_authorization`,
  `.handoff_until`, `.return_key`, `.return_hash`, `.return_client`, `.return_url` and `.keeps`: a guest's link and a
  native app's handoff proof 0.14 issued end with the upgrade, and a provider cookie a handoff wrote signs no one in.
- **A code is spent once:** its flow ends as it's redeemed, and the same code entered again (a lost answer's retry) is
  answered as no live code; send a new one.

## Levee.Identity
- **`LeveeIdentitySetup.CheckUpgradeAsync`:** the owner's check before anything is migrated.
- **A move begins only while its web is registered to take it,** its client's row read as it begins and held until it has:
  a web removed or changed meanwhile is answered `invalid_client`, the move consuming nothing, so a retry once it's
  registered again goes on.
- **A guest's provider cookie (one 0.14 wrote) is never renewed,** so no answer a guest's request got late writes the guest
  back over a person's sign-in.
- **The link-confirmation redirect, and the code's and pending login's cookies, carry the provider's path base,** so a
  provider mounted under a path (`/auth`) keeps them.

## Levee.Web
- **A sign-in carries a guest a first form made and never got the answer of:** begun with no session, it's given that
  guest back and merges it; a person's callback finds a guest claimed or made since its challenge and writes nothing, its
  try carrying the guest.
- **A sign-in begun from another site takes one step of the web's own first** (`/sign-in/continue`, `o.Paths.Continue`, its challenge
  protected, the app's handler not run again), so the browser's Strict antiforgery cookie is read; a browser with none is
  given its first.
- **A sign-out ends what the session holds as it's written,** read again across a sign-in's mark or move, and a sign-out
  with no session retries its claim's write; a sign-in's callback that loses writes and revokes nothing.
- **A token a refresh rotated after the browser signed out is kept with the sign-out's own before it's revoked,** so every
  replica's worker asks again until the provider acknowledges it; each record is asked alone.
- **A refresh is held to its session's generation, never its epoch:** a merge's mark no longer drops its rotated token.
- **`SignInAsGuestAsync` takes only a POST whose antiforgery token validates,** and a form key whose time no clock reads is
  `guest.key_missing`.
