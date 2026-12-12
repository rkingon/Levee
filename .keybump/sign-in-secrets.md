---
bump: minor
---

## Levee.Identity
- **A tenant's client secret, sealed and handed only to its provider's token request:** `ExternalScheme { Confidential = true }`
  makes a supplied scheme a confidential client, its secret sealed on the provider's row (keyed by the id the scheme's name carries) in a
  `[Credential]` record beside the issuer it was entered for, where the Composition's
  `services.AddLeveeSchemeSecrets<TRoot, TCredential>(r => r.<YourColumn>, c => c.<YourIssuer>, c => c.<YourSecret>)` says.
  Levee reads it as the code is redeemed, in the scope the scheme's read ran in, and sends it to the token endpoint of that
  issuer's own discovery alone, the app's `ICredentialOpenings` told; a secret entered for another issuer, copied from another
  row or out of the read's scope sends nothing. Refused at start without a supplied source, or with a column the app's store
  doesn't read.
- **A supplied provider is reached as a tenant's endpoint is:** its discovery, keys and tokens over https alone, each
  connection's addresses judged (no private address, the cloud's metadata or this machine), no proxy, cookie or redirect,
  whatever the app configures for every OpenID Connect handler; Levee redeems the code itself, the provider's words on a
  refusal never logged. `o.SignIn.ReachesLocalhost(builder.Environment.IsDevelopment())` reaches a provider on this machine,
  at its own authority alone, refused at start outside Development. The app's events, its `EventsType` too, run inside
  Levee's checks.

## Docs
- **[Its client secret](docs/sign-in.md#its-client-secret):** where a confidential scheme's secret is sealed and when it's
  sent; [security](docs/security.md#footholds): what a tenant's say over its provider can and can't reach.
