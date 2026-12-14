---
status: built
release: next
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Built: a guest's work moves once, at the very end of the sign-in that carries it, and nothing about the guest is decided
before. Every earlier step (a password, a passkey, a code, an external login, a sign-up, the app's provisioning of that
login) proves the person and records the move it would make, `identity.levee_guest_moves`, with the person as they proved
themselves (their stamp, their sign-in's id, when and how). The browser stays the guest: its cookie isn't touched, and it
carries the move on, by its id in the address it goes on to and a secret in a cookie of the move's own, to the step that
ends its sign-in: the authorization request it came from, once the app's decision (`Decides`) admits the person to that
client and a third party's member allowed it; a device's approval; or, for a sign-in on the provider's own pages, the
provider's Finish page. That step moves the guest, then issues the person's code, or, on the provider's pages, writes the
person's cookie in a step of its own the browser asks for after. A sign-in refused anywhere before that (the decision, a
consent denied, a device denied, the person's account changed since) moves nothing and leaves the guest's cookie, tokens and
work as they were; one that can't finish just now (the decision unanswered, the app's operation failing for a while) is
asked again by reloading the same request, the same proof, never a new code. A guest a web holds moves at the web's own last
step, `connect/guest/merge`, after its code was exchanged.

The move is the app's `Guests(...)` operation sent once, in the guest's partition, under a claim of the move's own that
commits in the operation's own transaction and is kept for good: that claim is the receipt. The operation is one
transaction (it declares no external effect, refused at start, and a write its handler sends, which would commit on its
own, is refused), so a claim not committed means nothing of it did. A refusal burns the claim, committing it for nothing, so
the operation and its refusal are decided where it commits, whichever comes first, and every finisher (the last step, its
reload, a web's retry, the sweep) reads the same answer: moved, refused, or not yet. One not yet is sent again, by the sweep
too, however long ago it began: nothing is ever stranded, undone or left for an operator. Moved, the guest is marked merged
with the move in one transaction, then its tokens and its account go; refused, the guest is as it was.

A move begins once, over the guest's row: the guest still a guest, the session it was carried by still not ended, no other
move of it under way. Ends never wait on a move: a sign-out, a revocation, a grant the app no longer admits, another guest's
handoff or link replacing it there, a web's end of it, each ends what it ends at once, so a move begins only over a session
not ended, and one begun goes on. A guest's tokens wait while its move is under way (its refresh answered
`temporarily_unavailable`, its grant kept), so nothing it sends after the move began goes through; one admitted before is the
guest's, in the partition the move grants the person.
Beginning a move, and every end of the guest's sessions, advance the guest's revision: a handoff or a link begun before
either (it read the guest, then a move of it began, refused or not) writes nothing, its proof unspent, the browser as it
was, and asks to try again; one begun after goes on. A sign-out sent while the browser still held the guest ends what its
moves became, the person's sign-in too, so a last step answered after it signs no one in; and every cookie written over a
guest's that no longer signs anyone in ends that guest's sign-in first. A code verified is its flow's until its sign-in is
made: asked again by the same flow (its answer lost), it verifies again, and the move it records is the same one.

**Why:** a guest's work is what the person came to keep; a refusal should cost them the sign-in, not the work. Every round
of the design that decided the guest early (a decision recorded before the operation, undone if the first send was refused,
left to an operator past the dispatcher's window, held by a turn of the guest's) left a refusal after the move, or a move
nobody could resolve, or a page that waited through one: the decision existed before the sign-in was over. Recording only
the proof, moving at the end, and keeping the outcome where the app's write commits leaves nothing to undo and nothing to
guess.

Not taken:
- **The person's cookie written at the sign-in page, the guest given back on a refusal:** the guest's cookie, once written
  over, is the browser's no longer, and writing it back is a response a later one can overtake. The browser stays the guest
  until the move, and a client sign-in that carried a guest writes no provider cookie at all.
- **A turn held across the send, and the first send's privilege to undo a refusal:** a turn lost with its connection lets a
  second sender in; the claim fences both outcomes where they commit, so no lock is needed.
- **A window past which a move is left to an operator:** the claim has no lifetime, so its outcome is always readable.
- **Per-session credentials for the provider's own cookie:** the provider's cookie is written only by a provider-pages
  sign-in's last step, which writes it only while the browser still presents the guest's sign-in the move carried; a guest a
  later replacement put there is held by its link or its app too.
