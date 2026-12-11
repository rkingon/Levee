---
status: built
release: 0.12.2
from: a consumer
---

# An authorization or sign-out error with no client to return to

Built: an error at `connect/authorize` or `connect/endsession` that can't go back to the client (its client id or its
redirect isn't one registered) is, to a browser (`Accept: text/html`), the provider's page on `_LeveeIdentityLayout`
naming the error, its description and the request's trace id, with the status OpenIddict gave it
([The pages](../sign-in.md#the-pages)). Anything else is still OpenIddict's plain text; an error that can go back to the
client still does, and the token endpoint's stay JSON.

**Why:** the bare text was a dead end for a person, who can't tell a mistyped link from an outage. The page is a view
rather than a routed page, since there's nothing to show at an address of its own, and an app restyles it as it does
every other: its own at the same path.
