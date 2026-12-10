---
bump: patch
---

## Levee.AspNetCore
- **`AddLeveeDevelopment()`'s reference says what it does with another request:** no result and no forwarding, so as the
  default scheme it's the only one read; a Host on Levee.Identity takes the provider's tokens alone, a command line's
  person signing in as a device does ([why](docs/decisions/development-authentication-beside-levee-identity.md)).
