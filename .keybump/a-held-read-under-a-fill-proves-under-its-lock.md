---
bump: patch
---

## Levee.EntityFrameworkCore
- **A member's or a parent's read sent under a read kept across scopes proves a credential the platform's only under a
  lock taken before its snapshot:** its repeatable-read snapshot predates its own lock on the credential's table, so its
  proof counts where the fill (or a read between) holds that table on the same database and connection settings; on
  another database (a connection chosen per call) the platform's credential is refused before it opens, where a policy
  changed in between could have been read as it was. See
  [the decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md).

## Levee.Http
- **The refusal says why:** a credential refused that way is named as the platform's, read where nothing held its table,
  with what to read it through instead.
