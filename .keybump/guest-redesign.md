---
bump: minor
---

## Upgrading
- **A guest's merge 0.14 decided and didn't finish refuses the upgrade:** the Identity store's migration `GuestMoves`
  raises, naming each guest, while one is decided and unfinished (`member` set, `promoted_at` and `deleted_at` not), since
  0.15 finishes none and only 0.14's finisher knows what its send did. Run 0.14 until its sweep has finished them, then
  deploy again; one 0.14 logged at Error as too old to send is an operator's to settle under 0.14 first
  ([Deploying](docs/deploying.md#from-014-to-015)).
- **Schema:** Identity gains `identity.levee_guest_moves`, `levee_guests.revision` and `.handoff_session`, and
  `levee_consent_requests.answer` and `.move` (migration `GuestMoves`); the unique index `levee_guests_pending_proof` goes.
- **A sign-in that carries a guest goes on to its last step before anyone is signed in:** the sign-in page records the
  guest's move and sends the browser on with `levee_move` in the address and a cookie of the move's own
  (`.Levee.Identity.Move.<id>`), to the authorization request it came from, a device's approval, or, on the provider's own
  pages, `Identity/Account/Finish`. The app's decision for the client is asked there, then the guest moves, then the code
  is issued: refused there, the client is answered `access_denied` where the sign-in page answered it, and the guest is as
  it was. A client's sign-in that carried a guest writes no provider cookie for the person, so the person's next
  authorization at another client asks them to sign in again.
- **`Guests(...)`'s operation is one transaction:** declared with `Effects.External` it's refused at start (enqueue a job
  from it instead, which commits with it), and a write its handler sends while it moves a guest is refused (make the
  change through its own ports). Its outcome is the claim it commits, so a move is never left for an operator: one whose
  send failed is sent again by the sweep however long ago it began.
- **Nothing waits on a guest's move any more:** a sign-out, a revocation, a handoff or a link ends the guest's session at
  once, where they answered `temporarily_unavailable` (or `guest_pending` at `connect/guest/end`) while a merge was decided;
  `guest_stranded` and `guest_pending` are gone. A guest's tokens wait while its move is under way (its refresh answers
  `temporarily_unavailable`, an access token is refused), so a write it starts after the move began is refused.
- **A browser's first guest is claimed per browser, not per form:** two first forms at once make one guest, the second
  answered `guest.unavailable` and its retry that guest, where each made its own; a form sent before the browser had its
  guest's cookie is told to try again, never given a second. `SignInAsGuestAsync` refuses a request the antiforgery check
  exempts (`DisableAntiforgery()`) or refused.
- **`IWebSessionStore` gains `RevokingAsync`:** a store of the app's own lists the keys of its unexpired records last written
  with `WebSessionRecord.Revoking`, which every replica asks again until the provider acknowledges each sign-out's
  revocation, whether or not the browser comes back. A store keeps such a record until its expiry, as any other (the web
  sets it far ahead while it holds a token).

## Levee.Identity
- **A guest's work moves once, at the end of the sign-in that carries it**
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)): after the app's decision for the client, a
  third party's consent, or a device's approval; never decided before, never undone. Its outcome is the app's claim,
  committed in the operation's transaction, and a refusal burns the claim, so the request, its reload, a web's retry and
  the sweep all read the same answer. A refusal anywhere before the move leaves the guest as it was; one that can't finish
  just now asks to try again with the same proof, never a new code, and a code's verification whose answer was lost
  verifies again for its own flow.
- **A replacement begun before a move of its guest writes nothing:** a handoff or a link reads the guest's revision first,
  and commits its spend and the end of the outgoing session only over it, with no move under way; one begun after goes on.
- **A sign-out sent while the browser held the guest ends what its moves became,** the person's sign-in included, so a last
  step answered after it signs no one in; a cookie written over a guest's that signs no one in ends that guest's sign-in
  first.
- **A web's sign-out over Levee.Identity's store ends the sign-in it clears with its own write:** every token of it refused
  from then, a rotation the web never received included, and a refresh's answer kept for replay isn't given again.

## Levee.Web
- **A browser's guest is one claim per browser and what it presents:** every form it sends converges on one guest, a lost
  answer is given back while the browser has never presented it, and a reservation over a session that isn't live is one
  per browser.
- **An explicit sign-out ends what its session moved to and the browser hasn't presented,** racing that one's first
  presentation on its own record: a sign-in's answer delivered after the sign-out signs no one in.
- **A sign-out's revocation is asked again by every replica until acknowledged** (`IWebSessionStore.RevokingAsync`,
  `WebSessionRecord.Revoking`), never left to the browser coming back.
- **A person's sign-in begun with no session takes the browser's guest claim before it writes,** and a guest's merge and a
  link's replacement of it each mark its session before asking the provider, so one begun from the same view goes on.
