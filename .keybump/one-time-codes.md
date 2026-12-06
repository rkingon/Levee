---
bump: minor
---

## Levee.Identity
- **One-time codes by email and text:** `EmailCodes(code => new <YourSend>(code.Address, code.Code))`, `SmsCodes(...)`:
  six digits, single use, ten minutes, five tries, counted towards lockout, a few an hour per address and per client
  address, kept as a keyed HMAC in `identity.levee_sign_in_codes`; sent by the app's own internal operation as the system,
  the code a `[Secret]` member alone; an operation that doesn't fit refuses the Host's start
  ([one-time codes](docs/sign-in.md#one-time-codes), [decided](docs/decisions/one-time-codes.md)).
- **The provider's sweep:** every ten minutes, on one replica at a time, as the identity role: spent codes, unused guests,
  unfinished promotions, OpenIddict's expired tokens ([the sweep](docs/sign-in.md#the-providers-sweep)).
