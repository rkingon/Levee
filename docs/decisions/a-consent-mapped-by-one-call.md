---
status: open
release: 0.17.1
from: a trial
---

# A consent's form, begin and callback mapped by one call

Not yet; for 0.18. A Host with no web maps a user's consent as four pieces: the page with the form, the begin, the
callback, and the refusal's page ([a user's consent](../connections.md#a-users-consent)). A web maps two routes and a
page. One call that maps the begin and the callback together, with a form page the app can replace (`o.Pages`), would
take a new public shape, and a fix release ships none. 0.17.1 makes the form's page a component, its token rendered by
`<AntiforgeryToken />`, and drops the separate `AddAntiforgery()` where the Host names its refusal's page.

Before it's built: where a Host part's pages are named and activated (the Host, a module's Host part, or both), since
the form is a page the app owns, under its layout, at a path it chooses. Its gate is the whole flow under a path base,
with moved routes, an app-rendered form, antiforgery bound to the session, and the callback's state checks.

**Why:** every app that takes a consent writes the same begin and callback, and only its form differs; but the form is
the app's page, so a shape that maps it has to leave the page the app's, which isn't decided for a Host part yet.
