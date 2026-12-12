---
bump: patch
---

## Levee.Identity
- **A provisioning is judged before its write, whichever path sends it:** the sign-in, a login linked or added, the
  sweep. The scheme must still resolve to its provider, provisioned in the partition its login was recorded in; where
  `EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)` is declared, its trust read must vouch now for the
  address the provider answered at the sign-in that attached the login (kept with the waiting provisioning until it's
  done). Otherwise nothing is written; a write committed before whose acknowledgement was lost is still recorded done,
  even where the write the app makes now reads back, as it's sent, in another partition or in none: the login's claim is
  read in the partition its provisioning was recorded in, and while that can't be read the provisioning waits.
- **A login whose provisioning hasn't committed isn't counted as a way in** when another login or passkey is removed.

## Docs
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions):** the judgment before the
  write; the example's write no longer checks the domain itself.
