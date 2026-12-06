---
status: built
release: 0.8.0
from: a trial
---

# Testing a web whose people sign in through the identity provider

Built: `Levee.Testing`'s `LeveeWebSession.CookieAsync(web.Services, accessToken, ("sub", ...))` makes the cookie the web's
own sign-in would have set, with the web's own cookie scheme, so its pages run as that caller and each platform call
carries the token, with no provider. `generate web` writes its test this way for a web whose Host references
Levee.Identity, and that web signs in through the provider in Development too.

**Why:** the generated test posted to Development's stand-in sign-in, which a web switched to the real sign-in no longer
maps, and an app's replacement faked `IAuthenticationService`, testing nothing of the web's sign-in. The cookie is the
seam: everything after it (its validation, its refresh, the forwarding) runs as it does in production.
