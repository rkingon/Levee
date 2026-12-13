---
bump: patch
---

## Levee.Identity
- **A scheme name that says no partition, made into a read scoped by the partition a name says, is offered nowhere,
  quietly:** anyone may post one (a bare Guid) to ExternalLogin or its callback, so it goes back to Login with no Error
  and no Fix blaming the app's read. A read whose own scope is missing for a name that does say its partition, or a scope
  missing further in, is still the app's to fix, logged as before.
- **The Logins page says when a login doesn't sign you in:** beside it, "waiting to be admitted here" while its
  provisioning hasn't committed, or "not offered here now" when its provider doesn't resolve, as removing another way in
  counts them. Adding a login whose provisioning is refused or doesn't finish, on the Logins page or by confirming it on an
  account, says so instead of going on as if it worked.

## Docs
- **[An address routed to its provider](docs/sign-in.md#an-address-routed-to-its-provider):** one tenant verifies a
  domain, held by a unique index over verified claims across every tenant's rows; the verification written through
  `IFlush` answers its declared `sign_on.domain_taken`. The example's domains are claimed, verified and read from that
  table; two first claims of a domain in one tenant at once are taken in turn, the second answered the first's proof or
  `sign_on.domain_claimed`, never the unique key's `conflict`.
- **[Its client secret](docs/sign-in.md#its-client-secret):** the tenant's first owner is its founder (`Join.Found`).
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions):** what the person sees
  while a login's provisioning waits.
