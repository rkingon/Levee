---
status: built
release: 0.12.0
from: a trial
---

# A generated form's refusal leaves focus on its submit button

Built: after a 422, `<levee-focus>` moves focus to the first refused field unless focus is already on a refused field of
the form the answer brought; the submit button htmx gives focus back to by its id, or a field that wasn't refused (Enter
pressed in it), no longer keeps it, and a `[data-focus]` heading the answer brought doesn't take it from a refused field. `generate form` keeps an id on every control, so a morph still keeps the reader's place.
The browser test's form has a submit button with an id, as a generated one does, and fails without the change.

**Why:** [Failures and 422](../web.md#failures-and-422) says focus follows the refusal. The generated submit button has an
id, so htmx gave it focus back after the swap, and `<levee-focus>` left focus anywhere inside the form where it was: a
keyboard or screen-reader user wasn't taken to the error.
