---
status: open
release: next
from: a trial
---

# An address routed to its sign-in method

Open, slotted into [0.14.0](../roadmap.md#0140): the app names a read that, given the address a person types, answers
the external scheme they sign in by, or none. Login asks it before offering a code, and sends a person whose address
answers a scheme to that provider. The Code page's send asks it too, so posting to the Code page directly gets an
address held by a provider no code. An address answering none keeps every declared method: codes, passkeys,
passwords, a hint, a guest's messages.

**Why:** a trial routing a tenant's people to their provider found no hook (`login_hint` only prefills), and replaced
Levee's Login page, which [the held decision](sign-in-pages-replaced-by-the-app.md) makes the app's own whole. That cost
passkeys, passwords, hints and the guest and linking messages, and still left a code one post to the Code page away for
an address the tenant's provider holds. The routing is the app's choice, so it's a read the app answers; asking it is
Levee's, so both pages ask it and a page replaced keeps it. The page's model stays internal, as that decision holds.
