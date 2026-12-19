---
status: held
release: 0.12.2
from: a consumer
---

# Sign-in's code and login pages replaced by the app's own

Superseded by [Sign-in's pages are the app's own components](sign-in-pages-are-the-apps-components.md): since 0.17.0 the
Host names its own component for each page (`o.Pages.Login<T>()` and the rest), Levee's handlers behind it, and the page
models stay Levee's.

Held: an app restyles every page at once by its own layout at the layout's path ([Sign-in](../sign-in.md)). A page it
replaces at the page's path is its own, handlers and all: a Login of the app's posts its code forms to the Code page
Levee keeps, and has no password or passkey handler of Levee's; a Code page of the app's has none of Levee's at all. Reopened
once a second app needs the page's model itself.

**Why:** one app has asked, and a page model made public carries the flow with it: an app's copy of it would be a second
sign-in.
