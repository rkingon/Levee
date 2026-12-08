---
bump: minor
---

## Levee
- **A user's consent, kept for the connection:** `OAuthGrant`, a value of the app's connection aggregate made with
  `OAuthGrant.New()` as the row is (a `uuid` column `AddLeveeConventions()` maps), whose tokens Levee keeps sealed in its own
  store, never on the row. A grant replaced, or its row removed, is disconnected in the same operation, or the save is
  refused; a row made again under the same key starts with no consent.
- **`provider.consent_required`** (the connection's grant can't be sent with: never consented, disconnected or spent) and
  **`provider.consent_superseded`** (a code delivered before, or a consent changed during the call).
- **LEVEE150, LEVEE151:** a refresh token or an authorization code exchanged by a form of the app's is refused; Levee
  exchanges both.

## Levee.Http
- **OAuth's authorization-code and refresh-token grants:** `AddLeveeAuthorizationCode<TSettings>(s => new AuthorizationCodeClient(...))`
  on a provider; the adapter takes `AuthorizationCode<TClient>` to `ConsentAsync` (the code recorded spent before it
  leaves, so a callback delivered twice exchanges it once) and `DisconnectAsync`, and sends
  `WithCredential(ProviderCredential.Granted(connection.Grant))`. Every send reads the grant from the store; an ended or
  refused token is refreshed by one node at a time, its claim committed before the form leaves and ended on no caller's
  time; a 401's retry is under the consent the call read, or not sent. A refresh that may have reached the vendor with no
  usable answer is spent, never sent again. The token endpoint's pipeline is Levee's alone, its transport reusing no
  connection and answering no challenge, and held to the origin the Host started with: settings that move it are refused
  before a code or refresh token is spent.
- **Levee's start checks run where a provider keeps grants** whether or not `AddLeveePostgres` registers its runner.

## Levee.EntityFrameworkCore
- **The grant store's read says whether a refresh token is kept, and a grant with none is retired once it's refused or has
  ended; a refresh's end says whether the consent changed since its claim:** `levee_oauth_grant_read`,
  `levee_oauth_refresh_begin` and `levee_oauth_refresh_end` change in place within 0.11.0's schema.

## Levee.Testing
- **`AddLeveeVendorWire("<provider>_authorization_code")`** fakes a token endpoint a user's consent is exchanged at.
