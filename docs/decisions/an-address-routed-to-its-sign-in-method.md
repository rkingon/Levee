---
status: built
release: 0.14.0
from: a trial
---

# An address routed to its sign-in method

Built: `o.SignIn.RoutesAddresses(address => ...)`, the app's internal read that answers, for the address a person types in
the one form sign-in keeps it, the external scheme they sign in by, or null for none. Levee asks it wherever a code would
be issued (the Code page's send, which Login's address fields post to, registering, a password's second factor) and again
where one is redeemed, so a code issued before the route took effect signs no one in and isn't spent (one
[its vendor checks](a-sign-in-code-its-vendor-makes-and-checks.md) is asked again once the vendor says right, and may be spent there). Only an answer of
none issues a code, and the app's delivery operation still decides whether it's delivered ([an address admitted before
its code](an-address-admitted-before-its-code.md)); a read that fails, or a scheme it names that isn't offered now,
issues none, and a code waiting on a read that failed works once it reads again. An address answering a scheme is sent
to that provider, back to the ExternalLogin page as its button sends a person, and an address answering none keeps every
declared method: codes, passkeys, passwords, a hint, a guest's and a linking login's messages. A Login of the app's that
posts to Levee's Code page keeps the check. A password's second code goes to the account's other confirmed address whose
route answers none, or to the provider. Removing a passkey or a login counts a confirmed address as a way in, or as a
password's second factor, only where its route answers none, read under the account's lock, so an account whose
address is routed never removes its last way in. The read is internal, never `[Cached]`, in no one's scope or a
platform read (to read every tenant's verified domains), and the Host doesn't start with it beside no code or no
external login. A Code page of the app's owns its handlers, as [the held decision](sign-in-pages-replaced-by-the-app.md)
says ([Sign-in](../sign-in.md#an-address-routed-to-its-provider)).

**Why:** a trial routing a tenant's people to their provider found no hook (`login_hint` only prefills), and replaced
Levee's Login page, which made the page the app's own whole. That cost passkeys, passwords, hints and the guest and
linking messages, and still left a code one post to the Code page away for an address the tenant's provider holds. The
routing is the app's choice, so it's a read the app answers; asking it is Levee's, so it's asked where a code is
issued, not by a page an app may replace. The page's model stays internal, as that decision holds. The provider an
address is sent to is visible to whoever types it, so an app routes by what isn't private, a domain a tenant verified.
