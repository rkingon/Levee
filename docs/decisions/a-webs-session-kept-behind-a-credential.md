---
status: built
release: next
from: an audit
---

# A web's session kept behind a credential, so a late response can't take it away

Built: a web's session lives in a session store every replica shares, and the browser holds only a credential for it,
one cookie per session (`.Levee.Session.<app>.<label>`), sealed, written once as the session begins and never again.
The ticket, its access token and its refresh token's rotation are the store's record, changed only over the record the
request read: a renewal is published over the generation it refreshed, an end (a sign-out, `LeveeSignIn.SignOut`, the
guard's end of a session whose refresh was refused) over the session's epoch, a sign-in moves the session it began
from to a new credential in one conditional write. So a response the browser receives last, whatever it was for, can
neither put back an older session nor delete a later one: a sign-out of a guest that another tab already signed out,
delivered after the browser started the next guest, ends nothing of it; a renewal delivered late writes nothing; a
spent refresh token is never put back over its successor. The browser's session is the latest-begun credential it sends,
and a sign-in's callback writes only over the session its challenge began from, so one that comes back to a browser
holding another session since (another tab's sign-in, a sign-out, another guest) writes nothing and offers to try again. An
ended or signed-out session keeps its credential, so every later sign-in on the browser moves on from it and one of two
wins. A credential is marked as the browser presents it the first time; until then a sign-in from the session it moved
on from (the browser never received its answer, or started over before it arrived) may take over from it, a conditional
write on its own record that its first presentation races, and begins after it, so its answer arriving later is the
older credential, retired, and once presented it's the browser's and the stale sign-in writes nothing. A guest the web
makes for a browser that holds a session that isn't live goes into a credential reserved first: the first try answers
`guest.unavailable` and writes it, the try after makes the guest in it, so the guest's first write is under a credential
the browser held before it, and no answer lost or late on the way takes it or signs it back in after a sign-out. A
visitor with no credential at all starts its guest in one request, under its form's key (`<GuestKey />`, an `HxForm`'s):
the form sent again from the same browser (the key is tied to its antiforgery cookie) after its answer was lost is that
guest again, never a second, and its first write, sent under the same key, is made once: an `HxForm`'s post fragment
that starts the guest itself sends it under the form's key with no code of its own, a send as no one before it taking none.

A web over Levee.Identity keeps its sessions there, with nothing configured: `identity.levee_web_sessions`, reached at
`connect/web/session` with the web's own client, its secret checked against the registration as it is on every call:
the registration and the session read in one statement, the session only beside the stored secret the client's was last
found to match, so a secret rotated or a client removed is refused at once on every replica, and nothing is cached.
A refresh naming its session is answered alike however often its refresh token is presented, from any replica, the
redemption and its answer committed together in the session's turn, and a refresh token two refreshes behind is answered
`levee_session_moved`, before it's read, so a delayed or retried request ends nothing. The turn holds a connection while
the refresh's checks take another, so it's admitted before it takes the first, with the rest of sign-in's work that holds
one (the sweep, a consent's turn, a way in removed under its lock), one fewer at once than the identity login's pool: at
a ceiling's least, refreshes at once take turns rather than all waiting on the pool, and a Host whose identity pool holds
one connection, however its size was set, is refused at start, since no refresh could finish. A web over another provider
registers its own store (`IWebSessionStore`: read, and write over the version read, atomically), and there a refresh
token goes to the provider from one replica at a time, claimed in the store, and one whose answer may have been lost is
never sent again: the session holds while its access token does, then ends. A refresh is claimed, asked and published by
the refresh its requests share, within its claim, so a request that stops waiting loses nothing the provider answered. A
sign-out revokes the refresh token of the ticket it cleared, kept with the end that cleared it until the provider
acknowledges it: asked under a bound of its own, never the request's, so a browser that disconnects as its sign-out lands
loses nothing, and asked again as the browser comes back, from whichever credential it goes on with, for as long as the
store keeps that credential's record (a day past its session's end). A provider whose discovery names no revocation
endpoint has nothing to acknowledge, and nothing is kept for it. A refresh answered
after the browser signed out of its generation revokes the token it was answered. A session an earlier release kept whole in its cookie moves into the store
at its first request, once, under an id its own sign-in fixed (its key in the app's ticket store, else its identity
token's `jti`, else its claims, whose cookie then reads as the import only with the token it was imported with), and that
cookie reads as the session only until it begins, ends or moves anew.

**Why:** the cookie was the session, and the browser applies cookies in the order responses arrive, after every check a
server can make. Two tabs signing a guest out, the browser starting another guest between the two answers, and the second
answer deleted the new guest's only credential; a renewal answered after the browser moved on wrote an older ticket over
the newer. No ordering of the web's own decisions reaches a response already on its way, so the cookie can't carry what a
late response could regress. A table the web's login owns is the store every web over Levee.Identity already reaches and
that compares and swaps in one statement, with no database of the web's own.

Not taken:
- **`IDistributedCache`:** it has no compare-and-swap, and a sign-out's conditional write spans the provider's answer.
- **Data Protection as the store:** it seals the record; it holds nothing a replica can arbitrate.
- **The session in the web's process alone:** a second replica never finds it.
- **One credential the browser keeps for good, the session behind it changing:** a credential that outlived a sign-in
  would sign in whoever planted it before; each session's credential is new, so a late response can only ever write or
  delete its own.
