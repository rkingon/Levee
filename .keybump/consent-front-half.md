---
bump: major
---

## Upgrading
- **An authorization request, a PKCE verifier or a callback of the app's own fails the build** ([LEVEE250](docs/rules.md#levee250-a-users-authorization-request-is-begun-by-levee), [LEVEE251](docs/rules.md#levee251-a-users-pkce-verifier-is-made-and-kept-by-levee), [LEVEE252](docs/rules.md#levee252-a-consents-callback-is-mapped-by-levee)). Grants consented to before keep working. The move ([A user's consent](docs/connections.md#a-users-consent)): the settings gain the vendor's authorization endpoint, `new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl)`, and the options its scope and parameters; the port's consent becomes `BeginConsentAsync(grant)` and `FinishConsentAsync(callback)`; the connect operation answers `OAuthConsentRequest` (`Idempotency.None`), the consent operation takes `OAuthConsentCallback`; the row's attempt and its `Restart`/`Finish`, and the web's own routes, go for `LeveeConsent.Begin` and `MapLeveeConsent` ([deploying](docs/deploying.md#from-016-to-017)).
- **Levee's schema keeps consents' attempts** (`levee_oauth_attempt` and its writers): run `migrationBuilder.UpgradeLeveeSchema()` and the runtime role's grants (`dotnet levee db grants`); a Host keeping grants doesn't start until both have ([deploying](docs/deploying.md#from-016-to-017)).

## Levee
- **`OAuthConsentRequest` and `OAuthConsentCallback`:** what a consent's begin answers and its callback's operation carries, in the contract language; `provider.consent_unknown` for a callback no attempt of the caller's waits for.

## Levee.Http
- **`AuthorizationCode<TClient>.BeginAsync(grant)` and `FinishAsync(callback)`:** Levee makes the authorization request (state, PKCE `S256`), keeps the attempt with the grant, its verifier sealed under the holder's purpose, and finishes it once, as the member who began it.
- **`AuthorizationCodeClient(authorizeEndpoint, tokenEndpoint, clientId, clientSecret, redirectUri)`, `AuthorizationCodeOptions.Scope`, `.Parameters`, `.AttemptLifetime`:** the vendor's authorization endpoint, scope as it spells it and its own parameters (Google's `access_type=offline`, Linear's `actor=app`); two providers' callbacks sharing a path are refused at start.

## Levee.Web
- **`LeveeConsent.Begin(operation, returnUrl)` and `MapLeveeConsent(callback, finish)`:** the browser bound to the attempt by a cookie, its `state` compared in constant time at the callback, and sent back to a local address alone.

## Levee.AspNetCore
- **`LeveeConsent.Begin(operation, returnUrl, caller)` and `MapLeveeConsent(callback, finish, caller)`:** the same, in a Host with no web, sent as the browser session's caller.

## Levee.EntityFrameworkCore
- **`levee_oauth_attempt`:** a consent's attempt kept with its grant, reached through Levee's writers alone; a disconnect or the row's retirement ends it.

## Levee.Analyzers
- **LEVEE250, LEVEE251, LEVEE252:** an authorization request, a PKCE verifier or a consent's callback of the app's own.
