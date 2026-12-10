---
status: built
release: 0.12.0
from: a trial
---

# A signed-out visitor posting a member's form loses what they typed, with no prompt

Built: a failure the platform answers `Unauthenticated` to an htmx request from a visitor who isn't signed in, on a web
that maps a sign-in (Development's or Levee.Identity's, both at `/_levee/sign-in`), sends the browser there with
`HX-Redirect`, and back to the page it was on (`returnUrl`), its path base kept; Development's form posts under the path
base too. A signed-in caller the platform refuses as no one, and a web with no sign-in, reload the page as before.

**Why:** the web answered the post 401 with a refresh, so that, as [Failures and 422](../web.md#failures-and-422) said,
the sign-in would take over; but the page `generate form --on` writes doesn't require one, so the reload showed the same
form, empty, and said nothing. Sending the browser to sign in holds for every page, written by hand or generated, without
requiring sign-in of a page that shows anyone something.
