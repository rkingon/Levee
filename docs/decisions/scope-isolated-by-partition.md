---
status: built
release: 0.0.1-alpha.6.1
from: a consumer
---

# Tenant data shared across a tenant's modes, when the scope is the tenant and its mode

Built: a table isolated by the scope's partition, `EnableScopePartitionIsolation(table, column)`
(`LeveeSchema.PartitionIsolation`, `dotnet levee db isolate <table> <column> --partition`). A scope key may have two
parts, `partition:subscope`; the policy holds the table's column to the partition, what's before the key's first `:`,
so every subscope of one partition (a tenant's live and test modes) reads and writes the same rows, another partition
reaches none, and a platform operation every row. It's Levee's policy, named and built as `Isolation`'s is, so the
grants admit the table as its policy is made and the Host's isolation check holds it as any other; the integration
tests prove it as the runtime role.

**Why:** between one scope's rows and every scope's there was no shape, so a tenant's data every mode reads needed a
policy written by hand over `split_part(levee_scope(), ':', 1)`, or a row pinned to one mode's scope by writing that
scope's key into it. Scopes with a tenant above them are the shape multi-mode and multi-environment apps converge on,
and one separator, read the same way by the database and by `WorkScope`, keeps the policy and the app agreeing on
where the partition ends.
