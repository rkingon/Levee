---
status: built
release: 0.13.0
from: a consumer
---

# A web's guest made on its own server, the first time it matters, with no redirect

Partly superseded by [A first-party app signs a person in from its own pages, server to
server](a-first-party-web-signs-a-person-in-server-to-server.md): since 0.19.0 a client registered first-party signs a
person in by a code from its own pages, so its why's "logging in stays a visit to the provider" holds only for the others; the
guest made on the web's server, and its merge, stand.

Built: `await HttpContext.SignInAsGuestAsync(ct)`, called by the web's endpoint on the visitor's first write, asks the
provider for a guest at its token endpoint with the web's client credentials (the guest grant, for a web the Tool registered
with `WebClientAsync(..., guests: true, ct)`), naming the visitor's address it counts by, and signs the browser in with the
web's cookie, so the same request's platform calls carry the guest's token. Browsing makes nothing; too many guests from the
address, a refusal or an outage is a failure the app shows (`guest.too_many`, 429; `guest.refused`; `guest.unavailable`).
Signing in is an ordinary visit to the provider, asked afresh (`prompt=login`); before the web writes the person's cookie it
asks the provider, server-to-server (`connect/guest/merge`), to merge the guest into them, proving both with the tokens it
holds, the person's issued for a sign-in made after its challenge began. The app's `Guests(...)` operation is sent once,
and a merge that doesn't finish is the failure page with the guest kept, finished or reported done on the next try from any
replica (a reference the challenge writes, for an hour), past the dispatcher's window left to an operator. Such a guest is
always merged, never promoted in place: a first-time person is a new account, and the guest's work moves by the operation.
It has no way back (no link, no `resume`, no native proof, never on the provider's cookie): it's held by that browser's
cookie alone, so its sign-out ends nothing at the provider. A sign-in begun with no guest that comes back to one the web
made meanwhile (another tab), or to a lapsed guest's merge still to finish, writes nothing: its failure page's try is a
sign-in that carries the guest, and the provider's session the person already had isn't ended. Every replica of the web
that answers the callback runs 0.13.0 before the web makes guests, as the Host does: an earlier one's callback has no
merge and writes the person's cookie over the guest. Since 0.15.0 the web's merge is the only way any guest's work moves,
the browser-started guest (`SignInAsGuest`) included, and no guest has a link ([a guest moved only by its web's
sign-in](a-guest-moved-only-by-its-webs-sign-in.md)).

**Why:** a visitor clicking "Start" was bounced across the provider's paths and its self-posting page to get a guest they
should never know exists. The web's server already holds the session, so it can ask for the guest itself. Logging in stays
a visit to the provider: a web posting a person's code or password to the provider is the password grant, which RFC 9700
rules out, and loses the provider's own session and passkeys. A pushed authorization request carrying the guest through
the browser was the other way, and was dropped: a web deployed before it would push without the permission as soon as the
provider offered it, and the binding would have to survive the cookie a promotion replaces. Merging after the person signs
in needs neither. The prerequisite is the app's: a web whose guests sign in admits a first-time person in its sign-in
decision, since the provider asks it before any merge could grant a membership; a rule like "no household, not signed in"
is the web's, where the sign-in lands (`LeveeSignIn.SignOut(returnUrl)`). The freshness check holds the provider's sign-in
to the web's challenge against the browser, not against the web, which already holds the guest's token and names its
visitor's address. Two first writes at once from a browser with no cookie yet can't be told from two visitors behind one
address, so they make two guests, the idle one swept; the app makes its guest on one action.
