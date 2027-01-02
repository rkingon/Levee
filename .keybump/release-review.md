---
bump: patch
---

## Levee.Analyzers
- **LEVEE004 refuses SQL calling an account's ending** (`levee_subject_end`, `levee_identity_account_end`), as it does a
  partition's: only `ICallerAccount.EndAsync` ends one.
