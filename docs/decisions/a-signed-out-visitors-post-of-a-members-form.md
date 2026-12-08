---
status: open
release: next
from: a trial
---

# A signed-out visitor posting a member's form loses what they typed, with no prompt

Open, slotted into [0.12.0](../roadmap.md#0120): a signed-out visitor posting a form whose operation needs a member is
taken to sign in, or the page `generate form --on` writes requires sign-in when its form does; never reloaded to the
same empty form.

**Why:** the web answers the post 401 with a refresh, so that, as [Failures and 422](../web.md#failures-and-422) says,
the sign-in takes over; but the generated page doesn't require one, so the reload shows the same form, empty, and says
nothing. Seen with the development sign-in; an identity provider's sign-in is yet to be tried.
