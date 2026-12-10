---
bump: patch
---

## Levee.Identity
- **Levee's own refusals at `connect/token` and `connect/authorize` carry no `error_uri`:** a client asking for an access
  word it wasn't registered for, a refresh after its sign-in ended and an account the sign-in decision refuses keep their
  `error` and `error_description`, and no longer point at OpenIddict's generic ID2024 or ID2015 page. OpenIddict's own
  refusals keep theirs ([why](docs/decisions/levees-own-token-refusals-carry-no-openiddict-page.md)).
