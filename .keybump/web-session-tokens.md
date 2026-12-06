---
bump: minor
---

## Levee.Web
- **The session's tokens kept:** `AddAuthentication().AddLeveeSignIn(configuration)` composes the web's cookie over OpenID
  Connect, refreshing the access token as the session goes on (`Recheck`, five minutes, or near its expiry) and ending the
  session when a refresh is refused; `MapLeveeSignIn()` maps `POST /_levee/sign-out`, revoking the session at the provider;
  `http.SignInAsGuestAsync(returnUrl)` starts a guest's session ([signing in](docs/web.md#signing-in),
  [decided](docs/decisions/session-tokens-kept-by-levee-web.md)).

## Levee.Cli
- **`generate web` writes `AddLeveeSignIn` and `MapLeveeSignIn`** outside Development, beside Development's own sign-in.
