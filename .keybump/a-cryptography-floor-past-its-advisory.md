---
bump: patch
---

## Levee.Web
- **`Microsoft.Bcl.Cryptography` 10.0.16 at least,** past [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg):
  `Microsoft.IdentityModel.Tokens`, which OpenID Connect brings, asks only for 10.0.2, which an app's restore refused
  (NU1903) where warnings are errors.

## Levee.Identity
- **`Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.16 and `Microsoft.Bcl.Cryptography` 10.0.16 at least,** past
  [CVE-2026-136581](https://github.com/advisories/GHSA-47j5-f64q-w7xc) and CVE-2026-128145.
