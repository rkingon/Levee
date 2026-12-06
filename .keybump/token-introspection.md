---
bump: minor
---

## Levee.Identity
- **Token introspection, `connect/introspect`:** a resource server registered with `LeveeIdentitySetup.ResourceServerAsync`
  checks any access token the Host issued, told Levee's claims alone; anything else is `active: false` and nothing more;
  each resource server at a bounded rate, 429 past it ([Sign-in](docs/sign-in.md#resource-servers),
  [built](docs/decisions/token-introspection-for-resource-servers.md)).
