---
bump: minor
---

## Upgrading
- **A guest's merge 0.14 decided and didn't finish refuses the upgrade:** `LeveeIdentitySetup.CheckUpgradeAsync`, first in
  the Tool, and the Identity store's migration `GuestMoves` raise, naming each guest, while one is decided and unfinished
  (`member` set, `promoted_at` and `deleted_at` not), since 0.15 finishes none and only 0.14's finisher knows what its send
  did. Run 0.14 until its sweep has finished them, then deploy again; one 0.14 logged at Error as too old to send is an
  operator's to settle under 0.14 first ([Deploying](docs/deploying.md#from-014-to-015)).
- **Schema:** Identity gains `identity.levee_guest_moves` and `levee_guests.revision` (migration `GuestMoves`); the unique
  index `levee_guests_pending_proof` goes.
- **`Guests(...)`'s operation is one transaction:** declared with `Effects.External` it's refused at start (enqueue a job
  from it instead, which commits with it), and a write its handler sends while it moves a guest is refused (make the
  change through its own ports). Its outcome is the claim it commits, so a move is never left for an operator: one whose
  send failed is sent again by the sweep however long ago it began.
- **Nothing waits on a guest's move any more:** a sign-out or a revocation ends the guest's session at once, where they
  answered `temporarily_unavailable` (or `guest_pending` at `connect/guest/end`) while a merge was decided;
  `guest_stranded` and `guest_pending` are gone. A guest's tokens wait while its move is under way (its refresh answers
  `temporarily_unavailable`, an access token is refused), so a write it starts after the move began is refused.
- **A browser's first guest is claimed per browser, not per form:** two first forms at once make one guest, the second
  answered `guest.unavailable` and its retry that guest, where each made its own; a form sent before the browser had its
  guest's cookie is told to try again, never given a second. `SignInAsGuestAsync` takes only a form posted with the
  antiforgery token its browser's cookie holds: a request the check exempts (`DisableAntiforgery()`), refused, or never
  made (no validation, no token) starts no guest (`guest.key_missing`).
- **`IWebSessionStore` gains `RevokingAsync`:** a store of the app's own lists the keys of its unexpired records last written
  with `WebSessionRecord.Revoking`, which every replica asks again until the provider acknowledges each sign-out's
  revocation, whether or not the browser comes back. A store keeps such a record until its expiry, as any other (the web
  sets it far ahead while it holds a token).

## Levee.Identity
- **A guest's work moves once, at the end of its web's sign-in**
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)): the web's merge, after the provider's
  authorization and the code exchange admitted the person; never decided before, never undone. Its outcome is the app's
  claim, committed in the operation's transaction, and a refusal burns the claim, so the merge, its retry and the sweep all
  read the same answer. A guest the web's sign-in moved is answered to its member alone (`guest_moved` to anyone else); one
  removed before its move began is answered `guest_gone` to every retry alike.
- **A web's sign-out over Levee.Identity's store ends the sign-in it clears with its own write:** every token of it refused
  from then, a rotation the web never received included, and a refresh's answer kept for replay isn't given again.

## Levee.Web
- **A browser's guest is one claim per browser and what it presents:** every form it sends converges on one guest, a lost
  answer is given back to a sign-in the browser begins presenting no session, presented since or not, and a reservation over a
  session that isn't live is one per browser.
- **An explicit sign-out ends what its session moved to and the browser hasn't presented,** racing that one's first
  presentation on its own record: a sign-in's answer delivered after the sign-out signs no one in.
- **A sign-out's revocation is asked again by every replica until acknowledged** (`IWebSessionStore.RevokingAsync`,
  `WebSessionRecord.Revoking`), never left to the browser coming back.
- **A person's sign-in begun with no session takes the browser's guest claim before it writes,** and a guest's merge marks
  its session before asking the provider, so of two begun from the same view one goes on.
