---
status: declined
release: 0.17.2
from: a consumer
---

# An API to end the web session the store keeps

Declined: the shapes are there. Where the sign-in lands, the app's own rule returns `LeveeSignIn.SignOut(returnUrl)`: the
session ended, its tokens revoked, the provider's sign-in ended too, then on to `returnUrl`. Code that answers the request
itself (a cookie event's own check, an endpoint whose answer isn't a redirect) signs out of the session's scheme,
`HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)` (a cookie event rejecting the principal as
well), which ends the session the store keeps as a sign-out does, its refresh token revoked beside it and asked again until
the provider acknowledges it, and the next request is no one; it sends the browser through no provider's sign-out ([Webs](../web.md#in-production)).

**Why:** the session's scheme is the web's session, store or not: its sign-out is the end, written conditionally on the
session the request read. Clearing the credential cookie by hand ends nothing: the record it names stays in the store. A
refusal before the sign-in's callback writes a session (the sign-in decision, `OnTokenValidated`) has no session to end.
