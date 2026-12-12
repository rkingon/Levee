---
bump: patch
---

## Levee.Identity
- **Readiness holds the identity role to what each declared sign-in feature writes:** `SELECT` on
  `identity.levee_external_schemes` where external logins are declared, `INSERT` there too where a source supplies schemes,
  and `SELECT`, `INSERT` and `UPDATE` on `identity.levee_provisionings` where `o.SignIn.Provisions` is declared.
- **A name the app's source can't make a read of is a scheme not offered:** the factory passed to
  `ExternalLogins(name => ...)` runs where the read's own failure is handled, so one that throws (a name it parses as a
  Guid) sends the challenge back to Login, logged, never a 500.
