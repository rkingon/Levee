---
status: built
release: 0.0.1-alpha.6.2
from: a consumer
---

# The app's roles made by a managed database's master, which doesn't own `public`

Built: `LeveeSchema.Roles(app, jobs)` (`dotnet levee db roles`) is run by whichever role makes roles: the owner, or a
managed database's master that isn't a superuser and doesn't own `public` (the app's owner does). It revokes PUBLIC's
`create` and `usage` on `public` as `public`'s owner, and `temporary` as the database's: the role running it is that
owner, inherits it, or sets role to it for that revoke alone. A master granted the owner `with inherit false, set true`
(which the role that made the owner may grant) can; one that can't is refused, the grant named, wherever PUBLIC still
holds what's revoked. Where PUBLIC holds nothing there's nothing to revoke, and making roles is all it needs. A role that
owns `public` or the database is refused as one of the app's, as the role running it already was.

Held: the call's shape. It takes no owner: each object's owner is read from the catalog, so a role passed couldn't
disagree with the database.

**Why:** Postgres takes a privilege back only as the role that granted it, and refuses a revoke outright from a role
holding nothing on the object. Run by a master that doesn't own `public`, `Roles` failed once PUBLIC's `usage` there was
gone, and before that only warned and revoked nothing, so the consumer lent the master `usage` as the owner around the
call. The revoke is the owner's in every hosting, so `Roles` makes it the owner's; who makes roles is the hosting's.
