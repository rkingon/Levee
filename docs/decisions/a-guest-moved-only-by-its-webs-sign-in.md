---
status: built
release: 0.15.0
from: the maintainer
supersedes: a-guest-beyond-one-browser
---

# A guest moved only by its web's sign-in

Built: a guest's work moves one way, its web's own merge (`connect/guest/merge`) at the end of the web's sign-in, after the
provider's authorization and the code exchange admitted the person ([a guest kept when its sign-in is
refused](a-guest-kept-when-its-sign-in-is-refused.md)). It moves every guest a web holds: one it made on its own server
(`SignInAsGuestAsync`), and one the provider started for it (`SignInAsGuest`, `levee_guest=1`), for which the provider writes
no cookie of its own: the web's session holds it, as it holds one it made.

Every other sign-in signs the person in as themselves and carries no guest; the guest stays as it was, usable on its web:
- the provider's own pages (a password, a passkey, a code, an external login, a sign-up), whatever they go on to; a code is
  spent once, its flow ended as it's redeemed, and a login chosen to add to an account is confirmed as for anyone;
- a third party's consent, and a device's approval (a guest's cookie there is asked to sign in first);
- a native app: its guest (the guest grant) stays its own, and its person signs in through the system browser.

Withdrawn: a guest's link back to itself (`/_levee/guest/link`, `LeveeSignIn.GuestLinkPath`, the provider's link pages) and a
native app's handoff of its guest to the browser (`connect/guest/proof`, `GuestHandoff`); what 0.14 issued of either ends
with the upgrade, which drops their columns. A take-back address a web's failure page once linked (`/_levee/guest?resume=1`)
answers nothing: Levee has no path of its own ([an app's routes are its own](an-apps-routes-are-its-own.md)). A guest's provider cookie an earlier release wrote is never written
back or deleted by a request it sent: a sign-out under it (the provider's page, or its web's end of the session) ends its
sign-in and leaves the cookie, so one answered after a person signed in on that browser leaves them signed in.

**Why:** after the 0.15 release review the maintainer simplified guests rather than fence another round of paths. It isn't
known that apps lean on guest merging much, and every way a guest was carried (the provider's pages, the authorization
request, a consent, a device, a passkey's enrollment, a native handoff, a link, the provider's own last page) was its own
class of race the review found: two credentials for one browser, each answer able to overtake another. A web's sign-in is
the conversion that matters, and its merge already proved both sides server-to-server; kept as the one path, it's the one
held.
