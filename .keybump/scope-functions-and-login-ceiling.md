---
bump: patch
---

## Upgrading
- **A login of the database's own that read an isolated table is refused once the owner's grants run:** `levee_scope()`
  and `levee_platform()` are revoked from PUBLIC, so such a login (a reporting or CDC reader that set `levee.scope` or
  `levee.platform`) read every tenant's rows, and its read is now denied; it reads through an operation, or, for what
  the app did, a drain's product events. A role that owns a writer of Levee's apart from the functions' owner is granted
  them first (`grant execute on function levee_scope(), levee_platform() to <role>`), or its next write in a scope is
  refused. The grants, and `UpgradeLeveeSchema()`, refuse while another role's grant still lets PUBLIC run either, naming the fix
  ([why](docs/decisions/a-login-not-levees-reads-no-isolated-row.md)).

## Levee.EntityFrameworkCore
- **PUBLIC loses its default execute on Levee's scope functions:** the schema, its upgrade and the grants each revoke it,
  so a role runs them only where it's granted them (the runtime role, by the grants) or owns them; a shared table stays
  readable by a login granted it ([Footholds](docs/security.md#footholds)).
- **`Postgres:Logins:<login>:MaxConnections` holds a Host's process to that many of a login's connections:** split
  between the operations' pool and one connection kept for Levee's writes beside an operation, at least 3; the start
  refuses two data sources of one login, and `LeveeDataSource.Create` refuses a ceiling over an unpooled data source or
  a host list. Unset, nothing changes ([A login's connections](docs/postgres.md#a-logins-connections)).
- **A context's connection is judged and held as the data source that made it, never by its settings:** one
  `SetDbConnection` puts in place, from a pool of identical settings, takes neither its provider's `VerifiedElsewhere`
  nor its place under the ceiling; a separate context's, the signal listener's and the start's isolation check's are
  judged for TLS before they open, as an operation's is.
- **The connection Levee writes beside an operation's is its data source's twin wherever the provider took the data
  source from:** a context configured with `UseNpgsql()` and a registered data source took a clone instead.

## Levee.Identity
- **With third-party clients, the identity login's least is 4:** sign-in's sweep holds a connection for its run while it
  takes another, as a consent does for its turn, so a Host whose identity login has a ceiling and pools fewer than three
  for sign-in is refused as it starts ([A login's connections](docs/postgres.md#a-logins-connections)).

## Docs
- **Deploying says what 0.12.2 asks of an upgrade:** no migration; the Tool's grants close the scope functions.
