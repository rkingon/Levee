---
status: built
release: 0.8.0
from: apps
---

# A user in several tenants, with a role in each

Built: membership (subject, partition, role) is Levee's table. The roles are declared once
(`LeveeOptions.Membership`), each with the access words it grants, the first the top one. A person's principal is an
`IMemberPrincipal`, its token naming no tenant; as a partition's unit of work opens, the database pins it to the caller's
membership there or refuses it (`scope.member`), and the dispatcher refuses a role that doesn't grant the operation's access
(`scope.role`), with no admission of the app's. `levee_scope()` answers no scope in a member's transaction its membership
didn't pin, so row-level security holds the same line. `IMemberships` changes memberships in the partition's own write, so
a membership commits with the write that grants it; one change at a time per partition, and none leaves it without a
holder of the top role (`scope.last_owner`). `MineAsync` lists the caller's own partitions, before it's in one. A member's
job or process is restored as the member, re-pinned as it runs.

**Why:** every app with tenants wrote a membership table, a mirror of it for its policies and an admission that checked
it, each able to disagree with the others, and the token carried a tenant claim that made a person one tenant's forever.
Identity's users are global; who belongs where is the scope's, read by the dispatcher and the database from one table.
Membership is per partition, so a tenant's modes share it; a client's credential stays bound to one scope key.
