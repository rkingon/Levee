---
status: built
release: 0.37.0
from: the maintainer
---

# An account ended is refused at every entry point from the commit that ends it

Built: the person's own write records the ending in the app's transaction, through a function in Levee's schema into a
table in sign-in's store, which the runtime role reaches through that function alone, only once the provider proves (a
fresh nonce it wrote, spent as the transaction finds it) that both reach the same live store. From that commit every
entry point reads it where it already reads what holds a sign-in: a token as it's used, a stream's recheck,
introspection, a code's or refresh token's redemption, a web's recorded refresh, the provider's cookie and every sign-in.
A client's own token isn't the account's. An address staff grant bound to the person is revoked, not unbound, and a
domain grant loses only their link. A finisher erases the rest after the commit, whole or not at all, run again by the
sweep until nothing is left; a sign-up at the address runs it first and gets a new subject. The subject's lock
(`levee_account:<subject>`) is read shared (staff's match, a staff connection kept) and taken by the ending and the
finisher as a partition's fence is, polled for up to ten seconds and never queued, so a shared taker beside a holder (a
write sent from inside a write) never waits behind one of them; an ending kept from it answers `store.contention`, a
finisher leaves it to the sweep. A token bound to a partition is held to it as it's used, and refused at the token
endpoint without ending the consent it came from. A web's own session ticket, which names no subject the provider reads,
lasts on pages the web renders alone until its next `Recheck` (five minutes by default), as a sign-in ended elsewhere
does; every call it forwards is refused at once.

**Why:** a cut-off at the commit is the only one a rollback can't leave half-done: the app's write and the ending are one
transaction, and what would otherwise outlive it (a locally validated token, a cookie, a recorded answer) reads the
ending where it's presented. The proof refuses the one mistake no name can catch: a provider connected to another copy
of the store would miss the ending and honor everything.
