---
bump: patch
---

## Levee.Web
- **A guest a browser's claim holds is never written over by a person's sign-in:** a callback that finds the browser's guest
  claim naming a live guest, presented since the callback left included, writes nothing, and its try (or any sign-in the
  browser begins presenting no session) gives that guest back and carries it into the merge.
- **Every challenge that can install a session takes the same-site step,** a guest's start (`/guest`, `o.Paths.Guest`) included; a guest's
  start whose browser holds a guest already is that guest, nothing asked of the provider. A continuation is checked as its own
  browser's before anything else: any other is the step taken again, what the app asked kept, and a browser that keeps no cookie
  through two steps is the page to try again, never a session bound to no browser.
- **One sign-in carries one transfer, recovered by its member alone:** two challenges at once share the guest's transfer; a
  callback is held to it; the session a merged sign-in moved on from keeps it until the browser presents the person's, so a lost
  last answer is recovered by that person's next sign-in, and another person's is refused (`guest_moved`), the browser as it was.
  A form starts no new guest while it's outstanding (the browser's guest claim is marked before the transfer is kept anywhere):
  `SignInAsGuestAsync` answers `unauthenticated`, and the browser signs in.
  An app's refusal (`guest_refused`) keeps it too, since a try begun before may still move the guest: that person's next try
  is answered the same while the sign-in is kept, another person's asks afresh. An explicit sign-out drops it and frees the
  browser for anyone's sign-in.

## Levee.Identity
- **A person's proof is bound to the authorization it was made for:** the provider's pages return to the authorization request
  with a proof of the sign-in made there (`levee_proved`: who, which sign-in, and the request's parameters, protected), a request
  that asked `prompt=login`, or whose way back brings a proof, goes on only for it, never for whichever cookie the browser
  presents by then, and an external login's callback signs in only for the challenge that started it (two at once for the same
  return included). A guest's merge takes only a person's token proved so.
- **A merge whose answer was lost is recovered by the person it moved the work to:** the web's done move is read before the
  guest's row, which the cleanup forgets, and again before any answer that the guest is gone; any other person is answered
  `guest_moved`. A settled move is kept at least a day from when it settled, whatever `GuestLifetime` is.

## Levee
- **A guest's write admitted before its move is ordered against it:** a guest's write takes a shared transaction advisory lock
  on the guest in the app's database and its standing is read again once it holds it; the move's operation takes it
  exclusively. So a write commits before the move reads the guest's work, or it's refused (`unauthenticated`), even under a
  `Guests(...)` operation that moves the records present when it runs. A write a guest's handler sends goes in its sender's turn, and the sender ends only once it has, so none outlives the lock it went under.

## Docs
- **A guest's sign-in states its guarantee** (docs/sign-in.md § Guests and the decision): exactly once, to the person who proved
  themselves at that authorization, or kept the guest's and usable, under any one lost, late or reordered response and two
  tabs; what's out of scope; and a seeded model-based test that checks it every run against a real web and Host.
