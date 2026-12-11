---
bump: patch
---

## Levee.EntityFrameworkCore
- **The owner's transaction across scopes is judged by the data source that opened it:** `LeveeOwner.AcrossScopesAsync`
  exempts an unverified connection only where `LeveeDataSource.Create` made its data source and let it connect unverified
  (in Development, or `VerifiedElsewhere`). A connection opened by hand with the same settings as such a source, or from
  one made unverified outside Development with no reason, is refused, where its settings alone had exempted it.
