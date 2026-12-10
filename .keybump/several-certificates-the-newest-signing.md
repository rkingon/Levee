---
bump: minor
---

## Levee.Identity
- **Several signing and encryption certificates** (`Identity:Signing:0:Path` and on, beside `Identity:Signing:Path`): the
  newest signs and encrypts, every one validates and decrypts; a newer certificate an older one outlives, or expires
  with, refuses to start.

## Docs
- **[Sign-in](docs/sign-in.md#certificates):** replacing a certificate.
