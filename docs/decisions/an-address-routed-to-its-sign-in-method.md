---
status: open
release: next
from: a trial
---

# An address routed to its sign-in method

Open, slotted into [0.14.0](../roadmap.md#0140): the app names a read that, given the address a person types, answers
the external scheme they sign in by, or none. Levee asks it, for the normalized address, wherever it issues a code (the
Code page's send, registration, a password's second factor), and again where a code is redeemed, so a code issued
before the route took effect signs no one in. Only an answer of none lets a code be issued, and the app's delivery
operation still decides whether it's delivered ([an address admitted before its
code](an-address-admitted-before-its-code.md)); a read that fails, or a scheme it names that can't be had, issues no
code. Login sends a person whose address answers a scheme to that provider, and an address answering none keeps every
declared method: codes, passkeys, passwords, a hint, a guest's messages. A Login of the app's that posts to Levee's Code
page keeps the check. Removing a way in counts a confirmed address as a code, or as a password's second
factor, only where its route answers none, so an account whose address is routed never removes its last way in. A Code page of the app's owns its handlers, as [the held
decision](sign-in-pages-replaced-by-the-app.md) says.

**Why:** a trial routing a tenant's people to their provider found no hook (`login_hint` only prefills), and replaced
Levee's Login page, which made the page the app's own whole. That cost passkeys, passwords, hints and the guest and
linking messages, and still left a code one post to the Code page away for an address the tenant's provider holds. The
routing is the app's choice, so it's a read the app answers; asking it is Levee's, so it's asked where a code is
issued, not by a page an app may replace. The page's model stays internal, as that decision holds.
