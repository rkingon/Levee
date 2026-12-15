---
status: built
release: 0.15.0
from: an audit
---

# A guest kept when the sign-in it promotes into is refused

Built: a guest's work moves once, at the very end of its web's own sign-in, and nothing about the guest is decided before. The
person proves themselves at the provider (a password, a passkey, a code, an external login, a sign-up, its provisioning) and is
signed in there as themselves; the guest isn't touched. The page returns to the web's authorization request bound to that
sign-in (who, which sign-in, and the request's every parameter, protected), so the request goes on for it alone, never for
whichever cookie the browser presents by then; its code and access token say so, and the merge takes no person's token that
doesn't. The provider then answers the web's authorization request, asking the app's decision (`Decides`) for the person and
this client, and the web exchanges its code, the decision asked again. Only then does the web ask the provider,
server-to-server, to merge the guest it holds (`connect/guest/merge`): one it made on its own server, or one the provider
started for it (`SignInAsGuest`). A sign-in refused anywhere before that (the provisioning, the decision at either step, a
person whose account changed) moves nothing, and the guest's session, tokens and work are as they were; the web's next sign-in
asks afresh.

The merge is recorded as a move, `identity.levee_guest_moves`, keyed by the web's transfer, so the same sign-in asked again (its
answer lost) finds its own. It begins once, under the guest's row: the guest still a guest, the session the web holds it by not
ended, no other move of it under way, the web still registered to take it (read as it is then, held until the move has begun).
The move is the app's `Guests(...)` operation sent once, in the guest's partition, under a claim of the move's own that commits
in the operation's own transaction and is kept for good: that claim is the receipt. The operation is one transaction (it
declares no external effect, refused at start, and a write its handler sends, which would commit on its own, is refused), so a
claim not committed means nothing of it did. A refusal burns the claim, committing it for nothing, so every finisher (the merge,
its retry, the sweep) reads the same answer: moved, refused, or not yet, sent again. Moved, the guest is marked merged with the
move in one transaction, then its tokens and its account go; refused, the guest is as it was. What a sign-in of the web's moved
the guest to is read first, before the guest's row (which the cleanup forgets) and again before any answer that it's gone: its
member recovers it, merged, whichever of the web's transfers carries the try, and anyone else is refused (`guest_moved`), so a
lost answer never lets another person be signed in over the work; that refusal's page names both ways on, the member finishing
their sign-in, or the browser signing out (a page of the web's whose form posts it), after which anyone signs in. A guest removed before its move began is kept as that, so a
retry is answered the same, and the person signs in without it; a session ended first (a sign-out) answers that. A guest's write
the platform admitted before the move takes a turn against it in the app's database (an advisory lock on the guest, shared by
its writes, the move's exclusive, taken as each transaction begins, and the guest's standing read again once it's held): it
commits before the move reads the guest's work, or it's refused. A write its handler sends goes in its turn, and the write ends
only once every write in its turn has, so none outlives the lock it went under. An app's refusal of the move keeps the web's
transfer, since a try begun before it may still move the guest: that person's next try is answered the same for the hour the
sign-in is kept, another person's asks afresh. While a move is under way the guest's tokens wait (its refresh answered
`temporarily_unavailable`, its grant kept). An end of the guest's session never waits on a move: it's ended under the guest's
row, so a move begins before it or never.

**The guarantee.** On the web's own sign-in path, under any single lost, delayed or reordered response (the browser's, or the
merge's own answer to the web) and any second tab of the same browser, the guest's work moves **exactly once**, to the person
who proved themselves at the authorization whose callback moved it; or it stays with the guest, and stays usable by the
browser that made it: its session, or the browser's next sign-in, which carries it. The web holds it so: a browser presenting
no session gets back the guest its claim holds as a sign-in begins, and a callback finds it there and writes nothing over it;
every challenge that can install a session, a guest's start included, takes the same-site step first; one sign-in carries one
transfer, which the person it moved the work to alone recovers, and the browser's cookie for them, lost, is recovered the same
way, from the session it moved on from. The provider holds it so: the person's proof is bound to the authorization, and what
the web's sign-in moved is answered before anything a cleanup forgets. `IdentityHostTests.GuestModel` checks it every run:
seeded schedules of guest forms, presentations, sign-ins in two tabs (the web's, the provider's alone, a guest's start,
from the web's own page or another site's link), sign-outs and guest writes, requests overlapping in flight, and exactly one
fault (a response lost or late, the merge's answer lost before or after it committed); every move once, to that callback's
person, with every note the guest wrote; every other guest's work still its own unless the browser signed out of it; and no
other person signed in over a moved guest before its member.

Out of its scope: a browser that deletes its own cookies (a session's or the antiforgery one); a cold browser's first pages,
loaded in two tabs before either has an antiforgery cookie, which are two browsers to the web until one cookie wins (each may
start a guest, and the one whose credential loses is retired); two or more independent faults at once; a browser's explicit
sign-out, which ends the guest it held; a job the guest enqueued, which runs as the guest in its partition whenever it runs; a
write a guest's handler sends without waiting for it that itself waits on its sender's commit (its sender waits for it first, so
neither ends); an operator removing the web's client or the guest's rows; clocks further apart than the 5 seconds the merge
allows a challenge's start. A browser whose guest went to one person is that person's to sign in on for the hour its sign-in is
kept, or until it signs out: another person's sign-in is refused meanwhile.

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
