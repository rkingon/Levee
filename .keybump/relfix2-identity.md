---
bump: patch
---

## Levee.Identity
- **A provisioning that committed while its acknowledgement was lost is recorded done whatever the operation made now
  resolves to:** a write the app makes again whose input, as it's sent, reads back in another partition or in none is
  refused before it runs, and the login's claim is looked up in the partition its provisioning was recorded in, so the
  retry clears the waiting provisioning with no second write.

## Docs
- **[A scheme 0.13.1 added as the app ran](docs/sign-in.md#a-scheme-0131-added-as-the-app-ran):** its tokens are held to
  the historical issuer by an ordinal `IssuerValidator`, since `ValidIssuer` alone also takes the issuer the provider's
  discovery names, and these logins bind none.
- **A tenant's provider configured with what sign-in can't use is refused before it's kept:** the example's
  `sign_on.configure` refuses an issuer with user info, a blank client id and a blank secret entered
  (`sign_on.client_invalid`), leaving the row as it was.
