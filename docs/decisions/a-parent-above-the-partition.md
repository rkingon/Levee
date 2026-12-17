---
status: built
release: 0.0.1-alpha.6.3
from: a consumer
---

# A parent above the partition, whose rows only its own partitions read

Built: `EnableScopeParents(table, partitionColumn, parentColumn)` names the table where each partition's parent is (a
project's organization), and `EnableScopeParentIsolation(table, column)` holds a parent's own tables (its members, its
vendor connections) so that every partition of that parent reads them, in each of its subscopes, no other partition
does, and only a platform operation writes them. Levee keeps a mapping in step with the app's table, statement by
statement, so moving a partition is an update of its row. The unit of work pins each transaction's parent as it opens,
so admission and handler read one parent's rows even if a move commits between them, and a kept read and a kept answer
are each held to the parent they were made under. Run on a table that was shared, the parent policy takes the shared
one's place, and a policy of the app's own beside it is refused.

**Why:** a consumer moved from a tenant and its modes to organizations above projects, each project with its modes. The
scope stayed the project's, and the organization's tables had no shape but shared across scopes. Every project could
therefore read every organization's rows, held to its own by a filter each handler had to remember. A list with no
filter would have picked another customer's vendor credential, and billed them. The policy is now the filter.

Not taken:
- **The organization in the key** (`org:project.mode`): two things packed into the subscope; isolation by project is
  lost; moving a project rewrites the key of every row and of its audit.
- **A parent named by the caller**, in an input or a principal: forgeable. Proving a project belongs to the organization
  named would take the database lookup this does once, in the policy.

An organization's own writes by its members, held to it rather than run as the platform's, are
[built](a-scope-at-the-parent-level.md) on a table opened to them (`EnableScopeParentWrites`); its membership is
[built](membership-at-a-parents-level.md).
