---
status: built
release: 0.13.0
from: a consumer
---

# Where Levee sends a browser to sign in, at a path the app owns

Superseded by [An app's routes are its own](an-apps-routes-are-its-own.md): since 0.15.0 the path is `o.Paths.SignIn`
where the web composes (`/sign-in` unless moved), and `LeveeSignInOptions.SignInPath` is gone.

Built: `LeveeSignInOptions.SignInPath` (`/_levee/sign-in` unless the app names one): SessionGuard's `HX-Redirect`, a live
page's `levee:sign-in` and its recheck's header, the failure page's fallback and `LeveeResults.Failure`'s redirect all read
it, under the web's path base, and `MapLeveeSignIn` maps Levee's sign-in there, so the path is answered by construction. A
path that isn't the web's own is refused as the web composes; one the web answers already (the provider's callbacks,
Levee's own paths) as it maps. Levee's start is told by its exact path, so an app's own page beneath it (`/account/checkout`
under `/account`) is still the app's start. A guest's session at it is challenged, carrying what it made; a person goes
straight back. An app's own route returning `LeveeSignIn.SignInAsGuest(returnUrl)` or `Results.Challenge(...)` was, and
stays, another way in, and with a guest made on the web's server none passes through `/_levee/guest`.

**Why:** a consumer's people saw Levee's paths in their address bar wherever Levee itself sent them to sign in. One path
every consumer reads, mapped where they read it, can't name a path nothing answers, so no start check is needed.
