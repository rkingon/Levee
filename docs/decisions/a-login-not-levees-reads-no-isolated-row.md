---
status: built
release: 0.12.2
from: a consumer
---

# A login of the database's own, granted SELECT on an isolated table, reads every tenant's rows by setting levee.platform

Built: `levee_scope()` and `levee_platform()`, which every policy reads the scope through, lose PUBLIC's default execute:
a role runs them only where it's granted them (the runtime role, by `LeveeSchema.Grants`) or owns them. A login granted
an isolated table and not them (a reporting reader, a CDC connector) is refused its read, permission denied, whatever it
sets `levee.scope` or `levee.platform` to. The schema, its upgrade and the grants each revoke PUBLIC's, so an installation is
closed by whichever of the owner's runs comes first, and each refuses while PUBLIC can still run either through a grant
another role made, which only that role can take back. A shared table's rows it still reads: its read policy is
`using (true)`, and shared data isn't partitioned. Levee's other roles read as they did, each by a policy of its own: the
drain's on the audit, the jobs role's on the queue; sign-in's store has no policy of Levee's. Where a writer of Levee's
is owned by a role apart from the functions' owner, that role is granted them before the upgrade or the grants run
(`grant execute on function levee_scope(), levee_platform() to <role>`), or its next write in a scope is refused.

**Why:** the policies are `TO PUBLIC`, and the settings any session may set, so a login granted a table read it as the
platform. Holding the two functions closes that for every policy at once, and leaves the policies, and the checks that
read them (the start's, an OAuth connection root's), as they were. A role that read an isolated table that way read
every tenant's rows; it now reads through an operation, or, for what the app did, a drain's product events (a drain
reads the audit, never the app's tables).

Not taken: policies `TO` the runtime role. Each policy, and each check that reads one, would change, and the order a
deploy upgrades in (the schema while the old Hosts serve) would need a release of its own.
