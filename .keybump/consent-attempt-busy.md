---
bump: patch
---

## Levee.Http
- **A callback that comes while a later begin of its connection is still in flight is `store.unavailable`, not
  `provider.consent_unknown`:** nothing is spent, and the browser's consent cookie is kept. If that begin rolls back,
  the same callback still finishes. If it commits, the callback is then `provider.consent_unknown`, as before.

## Levee.EntityFrameworkCore
- **`levee_oauth_attempt_finish` answers whether another transaction held the attempt.** `LeveeSchema.Upgrade`
  recreates the function; no schema version changes.
