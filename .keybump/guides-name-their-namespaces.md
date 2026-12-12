---
bump: patch
---

## Docs
- **The guides name the namespace a snippet's types come from where the scaffold doesn't import it:** `using
  Levee.Identity;` for `AddLeveeIdentity` and `LeveeIdentitySetup` (the Host, the Tool, the test fixture) and `using
  Levee.EntityFrameworkCore;` for a migration's `AddLeveeSchema`.
