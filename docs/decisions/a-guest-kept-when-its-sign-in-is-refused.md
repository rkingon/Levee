---
status: built
release: next
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Built: a guest's work moves once, at the very end of its web's own sign-in, and nothing about the guest is decided before.
The person proves themselves at the provider (a password, a passkey, a code, an external login, a sign-up, its
provisioning) and is signed in there as themselves; the guest isn't touched. The provider then answers the web's
authorization request, asking the app's decision (`Decides`) for the person and this client, and the web exchanges its code,
the decision asked again. Only then does the web ask the provider, server-to-server, to merge the guest it holds
(`connect/guest/merge`): one it made on its own server, or one the provider started for it (`SignInAsGuest`). A sign-in
refused anywhere before that (the provisioning, the decision at either step, a person whose account changed) moves nothing,
and the guest's session, tokens and work are as they were; the web's next sign-in asks afresh.

The merge is recorded as a move, `identity.levee_guest_moves`, keyed by the web's transfer, so the same sign-in asked again
(its answer lost) finds its own. It begins once, under the guest's row: the guest still a guest, the session the web holds it
by not ended, no other move of it under way, the web still registered to take it (read as it is then, held until the move has
begun). The move is the app's `Guests(...)` operation sent once, in the guest's partition, under a claim of the move's own
that commits in the operation's own transaction and is kept for good: that claim is the receipt. The operation is one
transaction (it declares no external effect, refused at start, and a write its handler sends, which would commit on its
own, is refused), so a claim not committed means nothing of it did. A refusal burns the claim, committing it for nothing, so
every finisher (the merge, its retry, the sweep) reads the same answer: moved, refused, or not yet, sent again. Moved, the
guest is marked merged with the move in one transaction, then its tokens and its account go; refused, the guest is as it
was. A guest gone before its move began (merged by another sign-in, or removed) is kept as that, so a retry is answered the
same, and the person signs in without it; a session ended first (a sign-out) answers that. While a move is under way the
guest's tokens wait (its refresh answered `temporarily_unavailable`, its grant kept). An end of the guest's session never
waits on a move: it's ended under the guest's row, so a move begins before it or never.

**Why:** a guest's work is what the person came to keep; a refusal should cost them the sign-in, not the work. Every round
of the design that decided the guest early left a refusal after the move, or a move nobody could resolve. Moving it at the
end of the web's sign-in, once the provider and the app have both admitted the person, and keeping the outcome where the
app's write commits, leaves nothing to undo and nothing to guess.

Not taken:
- **Moving the guest at the provider:** at its pages, at the authorization request, at a consent or a device's approval.
  Every guest that can still be carried is held by its web, which merges it at the end of the same sign-in, so a move at the
  provider is a second path to the same guest, and each one the release review found its own race ([a guest moved only by
  its web's sign-in](a-guest-moved-only-by-its-webs-sign-in.md)).
- **The person's cookie written first, the guest given back on a refusal:** a cookie written over is the browser's no
  longer, and writing it back is a response a later one can overtake. The provider writes no guest's cookie at all.
- **A turn held across the send, and the first send's privilege to undo a refusal:** a turn lost with its connection lets a
  second sender in; the claim fences both outcomes where they commit, so no lock is needed.
- **A window past which a move is left to an operator:** the claim has no lifetime, so its outcome is always readable.
