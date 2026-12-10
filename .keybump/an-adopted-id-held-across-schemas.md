---
bump: patch
---

## Levee.EntityFrameworkCore
- **`LeveeOwner.AdoptClientAsync` refuses an id another schema's registered client holds** before that client's first token
  too: its look into the other schemas never found a row there, so two schemas could each adopt the same id, and their
  tokens the same subject. It now looks where the Tool's save of a client does, by the same lookup.
