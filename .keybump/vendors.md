---
bump: minor
---

## Levee.Http
- **An answer read only so far:** every provider's answer is read up to `ProviderOptions.MaxAnswerBytes` (4 MiB, set per registration), a tenant's endpoint's and a token endpoint's included; past it, the send is `provider.unexpected_response`, never tried again ([decision](docs/decisions/an-answer-read-only-so-far.md)).
