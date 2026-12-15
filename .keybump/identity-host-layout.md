---
bump: patch
---

## Repository
- **Levee.Identity.Host's sources have a folder per concern:** `Setup/` (the Tool's owner work), `Store/` (its contexts,
  the identity login's connections, readiness and the sweep), `SignIn/`, `Provider/` (the OpenIddict server's own, whatever
  the client), `Guests/`, `Sessions/`, `ThirdParty/` (consent-based clients), `Schemes/` and `Dev/`, with registration at
  the root. Moved only: namespaces and migration ids are unchanged, `Areas/Identity/Pages` and `Migrations/` stay where they
  were, and the built assembly's types, attributes and IL are the same.
