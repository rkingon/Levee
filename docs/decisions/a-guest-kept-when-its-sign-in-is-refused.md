---
status: built
release: next
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Built: a guest's work moves last, once nothing else can refuse the sign-in that carries it. The account's provisioning
commits first, Identity's checks pass, and the app's decision (`Decides`) is asked for the client the sign-in goes back
to, as that authorization request asks it, before the guest is merged. A sign-in any of them refuses, or that fails,
signs no one in and leaves the guest's cookie, tokens and work as they were, with nothing decided for the sweep to
finish; signed in again once admitted, the guest moves then. Nothing is attached to a guest, and no guest is promoted in
place: a guest signing up, by a password, a passkey, a code or an external login, gets the account that sign-up makes
with no guest on the browser, and is merged into it, as a web's guest already was. A login an earlier release attached
to a guest moves to an account of its own at its next sign-in, its provisioning with it as it was recorded; a password
registration an earlier release began on a guest merges it into the account its code confirms, and a promotion it
decided in place is still finished, once.

The client is read from its registration as it is now, whether or not the app declares `Decides`: one removed while the
sign-in was under way is refused, as is a return address carried through more of the provider's pages than are followed,
or naming two, whose client can't be read. A merge `Guests(...)`'s operation refuses on the sign-in's own first send, with
nothing committed for it (no write it sent, no external effect it ran), is undone in the guest's turn before any other
finisher sees it: the sign-in says the work couldn't be moved, and the guest is as it was, its refresh having waited
(`temporarily_unavailable`) rather than ended meanwhile. A refusal any later finisher is answered leaves it decided, for
the sweep or an operator. Until a decided merge is finished or undone, nothing else takes the guest's browser: a sign-in
there (a retry, another tab) signs no one in and asks to try again, a code asked for is sent none and the one already
sent still signs in, a native app's handoff or another guest's link waits, and a web's merge for another transfer is
answered unfinished rather than gone, so a refusal gives the guest back to the cookie or session that still holds it. A
handoff, a link or a code's send holds the browser's guest's turn from its last check until it's done (the proof spent
and the cookie written, the code made and its flow), so a merge decided after the page first looked waits for it rather
than racing it. A web's session whose token expires meanwhile is kept: the provider answers its refresh
`temporarily_unavailable`, and the web refuses that request (`session.unavailable`) without clearing the cookie, whose
refresh token may be a guest's only credential, and asks again on the next. Only one decided past the dispatcher's window, found so in the guest's turn where no send that could undo
it is in flight, lets them go on without it. Every finisher does what its turn does on the turn's own connection, so
finishers and the sweep never all wait on the identity login's pool, and the promotion runs in the guest's partition as
it's read back from its wire, never another.

**Why:** a guest's work is what the person came to keep; a refusal should cost them the sign-in, not the work. A guest
promoted in place couldn't be provisioned first: its subject is provisioned only once no other attempt can take its
credential, and its promotion, the app's write, can't be rolled back by Identity's transaction. Nor could its credential
be attached and taken off again without moving its stamp, which ends its cookie and its tokens. An account of its own
has neither problem.

Not taken:
- **Undoing a merge any finisher is refused:** a send after one whose answer was lost, or that a Host stopped after, can't
  tell its refusal (an admission reading what the first send made, a promoter renamed since) from nothing having
  committed; only the send that made the decision, holding its turn, knows no send came before it.
- **Moving the guest at the authorization request instead:** the browser's cookie would be the person's while the guest
  waited, and an in-place promotion or a third-party consent would each need a pending transfer of its own. The decision
  is asked once, just before the move; one that answers otherwise a moment later, at the authorization (unanswered just
  then, or reading the membership the move granted), is past it.
- **A password, passkey or code attached to the guest once admitted:** a password chosen before its code would wait
  somewhere outside Identity until the code came, and an attach that the app's write then failed, or another browser's
  attempt beat, would still be taken off the guest again. The guest's subject becoming the person's is all it kept, and
  the app's `Guests(...)` operation already moves a guest's work to an account that isn't it.
