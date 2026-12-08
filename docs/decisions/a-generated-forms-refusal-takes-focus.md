---
status: open
release: next
from: a trial
---

# A generated form's refusal leaves focus on its submit button

Open, slotted into [0.12.0](../roadmap.md#0120): after a 422, focus moves to the first field refused, in a form
`generate form` writes as in one written by hand.

**Why:** [Failures and 422](../web.md#failures-and-422) says focus follows the refusal. The generated submit button has
an id, so htmx gives it focus back after the swap and `<levee-focus>` leaves it there: a keyboard or screen-reader user
isn't taken to the error.
