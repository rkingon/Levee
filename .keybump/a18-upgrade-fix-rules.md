---
bump: minor
---
## Levee.Analyzers
- **LEVEE280, a Host that adds an external sign-in scheme declares external logins:** a scheme whose options are a remote
  handler's (`AddGoogle`, `AddOpenIdConnect`, `AddOAuth`, any `AddRemoteScheme`), added on sign-in's authentication or the
  Host's own, where the Host's sign-in declares no `o.SignIn.ExternalLogins()`, fails the build with where to declare them;
  the start still refuses one added only as the app runs.
- **LEVEE253 names the removed consent calls however they're spelled:** `Levee.Web.LeveeConsent.Begin(...)`,
  `global::Levee.AspNetCore.LeveeConsent.Begin(...)`, an alias of the removed type, and the extension's static call
  `LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, ...)`, where only the bare call was named.

## Levee
- **Every Fix and guide shape composes a Host side as the build lets it:** a message or a needs entry that told a Host to
  write `AddLeveeIdentity(configuration, environment, o => ...)`, `.AddGoogle()` on what it answered, or
  `MapLeveeIdentity()` (which LEVEE196 refuses) now writes `builder.AddLeveeHost(host => host.Identity(o => ...,
  auth => auth.AddGoogle(...)))` and `app.MapLeveeHost()`; messages name sign-in as the Host's, not by the call. A test
  holds every Fix and shape to it.
