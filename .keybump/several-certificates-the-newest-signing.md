---
bump: minor
---

## Levee.Identity
- **Several signing and encryption certificates** (`Identity:Signing:0:Path` and on, beside `Identity:Signing:Path`): the
  newest signs and encrypts, every one validates and decrypts. A certificate not yet valid refuses to start (OpenIddict
  picks the one it uses once, as the Host starts, so add a replacement once it's valid, and restart or deploy), and so
  does an older one that outlives, or expires with, the newest; an older one already expired is tolerated.

## Docs
- **[Sign-in](docs/sign-in.md#certificates):** replacing a certificate.
