---
status: built
release: 0.12.0
from: a consumer
---

# A partition's rows it reads and only the platform writes

Built: `migrationBuilder.EnableScopePartitionReadOnly(table, column)` (`LeveeSchema.PartitionReadOnly`, `dotnet levee db
isolate <table> <column> --partition --read-only`) holds a table by the scope's partition, as `EnableScopePartitionIsolation`
does, for reads alone: an operation in any subscope of the partition its column names reads the rows, another partition
reads none, and only a platform operation writes them, as a shared table is written. It's Levee's policy, so the grants
admit it, the Host's start holds it as any other, and run on a table under another of Levee's isolations it takes their
place; a policy of the app's own beside it is refused. A scope's write held to a root on it is refused at start, since its
commit's hold could never be taken. A delivery whose connection is a row of such a table is bound to the row's partition,
its caller a `ConnectionInScope`, as a partition's own line is; a fill kept for every tenant refuses its credential, since
it's a partition's, not the platform's. A row the platform wrote takes its partition, so no one founds a partition the
platform has already kept rows for.

**Why:** what the platform decides for a tenant (its plan, its limits, the account it was provisioned, a project's own row
under its organization) is the tenant's to read and never to change. Shared across scopes, every tenant read every other's;
isolated by partition, the tenant could rewrite its own plan. The app's own policy for it was neither granted nor vouched
for by the start, and a delivery couldn't be bound to it.

The cost, recorded: a table's isolation is proven once per database by a running Host's inbound sources, so Hosts that
classified a root's table before its isolation changed keep their classification until they restart. Change one that
connections are read from with no Host running on the old one: drain them, convert the table, start fresh ones. Kept reads
move on as the table's policy changes, as they do for `EnableScopeParentIsolation` and `EnablePlatformOnly`, except a read
kept for every tenant (`AcrossScopes`), which is kept its seconds whatever commits, a conversion as any write. An
installation is upgraded to 0.12.0 before a table is made read-only (the installer refuses otherwise), since an earlier
schema founds a partition without looking at these rows.

Not built: a read-only scope (the exact key, no partition). The partition is the whole key where it has no `:`, so a
partition's read-only table already holds a scope without subscopes.

Not supported: a connection's OAuth grant on a row of such a table. A user's consent is kept on a row its scope writes,
so removing the row disconnects it; a read-only row is the platform's to write, and a grant is never the platform's. The
grant's writer proves the table's isolation from its policy and refuses this one as it refuses an unisolated table
(`LV004`), the refusal naming `EnableScopePartitionReadOnly`: keep a connection a tenant consents to on its own isolated
table, with the platform's row beside it.
