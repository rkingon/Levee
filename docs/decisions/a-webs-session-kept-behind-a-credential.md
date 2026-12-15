---
status: built
release: 0.15.0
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
older credential, retired, and once presented it's the browser's and the stale sign-in writes nothing. An explicit
sign-out sent while the browser still presents a session that moved on ends what it moved to and the browser hasn't
presented, first, as a conditional write on that one's own record that its first presentation races: a sign-in's answer
delivered after the sign-out signs no one in, and one the browser presented first is kept. A recovery that began before the
sign-out never takes over what it ended.

A browser's guest is one claim per browser and what it presents, never per form, in the store under the antiforgery cookie
its pages share (a request the antiforgery check exempted or refused starts none): every form it sends at once converges on one guest, or is told to try again
(`guest.unavailable`) before any of them writes under a second. A visitor with no credential at all starts its guest in one
request; the form sent again after its answer was lost, or another tab's, is that guest again, given back while the browser
has never presented it, and once it has, a form sent before the browser had it is told to try again, never given a second;
a page rendered after it was presented, its session cookie lost, begins anew. A person's sign-in begun with no credential
takes that claim before its callback writes, so a first guest made meanwhile keeps the browser. A browser holding a session
that isn't live puts its guest in a credential reserved first, one per browser over what it presents, so every form it
sends goes on into the same one, and the guest's first write is under a credential the browser held before it. Each form's
key (`<GuestKey />`, an `HxForm`'s) is its first write's, made once: an `HxForm`'s post fragment that starts the guest itself
sends it under the form's key with no code of its own, a send as no one before it taking none. A merge of the browser's
guest marks its session before it asks the provider, so of two begun from the same view one goes on.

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
sign-out over Levee.Identity's store ends the provider's sign-in of the ticket it clears with its own write, in one
transaction there: every token of it is refused from then, a rotation the web never received included, and a refresh's
answer kept for replay isn't given again. Over a store of the app's own, the sign-out revokes the refresh token of the
ticket it cleared, kept with the end that cleared it until the provider acknowledges it, the record marked
(`WebSessionRecord.Revoking`) and kept as long as it holds one: asked under a bound of its own, never the request's, and
asked again by every replica from the store (`IWebSessionStore.RevokingAsync`), whether or not the browser comes back. A
token is forgotten only once the provider's revocation endpoint acknowledges it: a provider whose discovery names none keeps
it, logged at Error. A refresh answered after the browser signed out of its generation revokes the token it was answered.
Such a web says, as it composes sign-in, that its provider ends every refresh token rotated from one it revokes, or never
rotates one (`LeveeSignInOptions.ProviderRevokesRotatedTokens`), and doesn't start without it: a rotation no replica kept
is ended by the token it replaced. The record a refresh is claimed on is marked `Revoking` while the claim holds, so every
replica's revoker finds it; a claim no one published (its replica stopped, its answer lost) has the token it refreshed
queued and revoked, with or without the browser, and so does a session that ends while its refresh is claimed. A successor
answered after another replica took its claim as abandoned is never published over it, and is queued as well. A sign-in
that replaces a session owes no revocation of its own, a claimed rotation's included, as before (the provider's sign-in they
came from may be the new session's too); what the replaced session owed already goes on with the new one. A rotated
token the store doesn't take as it's answered is held by the replica it reached, published or queued for revoking on each
pass of its revoker until the store answers. A record a replica can't open yet (its key ring not refreshed) is written over
by no sign-out, nor by a sign-in where it's marked `Revoking`: the request is refused for a replica that opens it, so no
token it holds to revoke is dropped. A session 0.14 kept whole in its cookie
isn't carried ([a 0.14 session signs in again](a-0-14-session-signs-in-again.md)): its cookie is deleted at its first
request, and the person signs in again.

**Why:** the cookie was the session, and the browser applies cookies in the order responses arrive, after every check a
server can make. Two tabs signing a guest out, the browser starting another guest between the two answers, and the second
answer deleted the new guest's only credential; a renewal answered after the browser moved on wrote an older ticket over
the newer. No ordering of the web's own decisions reaches a response already on its way, so the cookie can't carry what a
late response could regress. A table the web's login owns is the store every web over Levee.Identity already reaches and
that compares and swaps in one statement, with no database of the web's own. A guest claimed per form left two forms of one
browser two guests, the browser keeping one; a sign-out over a session that had moved left its successor to sign the
browser in; a revocation retried only as the browser came back was never retried if it didn't. A rotation a replica
received and lost with itself left a live token no one held, and only the provider can end that, by the token it replaced.

Not taken:
- **`IDistributedCache`:** it has no compare-and-swap, and a sign-out's conditional write spans the provider's answer.
- **A list of pending revocations of its own, beside the records:** the end and its listing would be two writes, and a
  stop between them loses the token; the record the end writes carries the mark itself.
- **Data Protection as the store:** it seals the record; it holds nothing a replica can arbitrate.
- **The session in the web's process alone:** a second replica never finds it.
- **One credential the browser keeps for good, the session behind it changing:** a credential that outlived a sign-in
  would sign in whoever planted it before; each session's credential is new, so a late response can only ever write or
  delete its own.
