---
bump: patch
---

## Levee.Http
- **A connected platform's own fault partway through a subscription is `provider.unavailable`,** transient, and its rate limit
  `provider.rate_limited`, as either is on a call. Each reached the adapter as the platform's own code, which `MapRefusals`
  made `provider.unexpected_response`, never worth another try.
