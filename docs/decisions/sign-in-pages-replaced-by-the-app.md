---
status: held
release: next
from: a consumer
---

# Sign-in's code and login pages replaced by the app's own

Held: an app restyles a page with its own at the same path, posting to Levee's handlers as the default does, or every
page at once by the layout's ([Sign-in](../sign-in.md)); the flow behind them (codes, lockout, a guest's promotion) stays
Levee's. Reopened once a second app needs the page's model itself.

**Why:** one app has asked, and a page model made public carries the flow with it: an app's copy of it would be a second
sign-in.
