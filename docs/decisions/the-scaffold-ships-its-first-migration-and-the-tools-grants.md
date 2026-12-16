---
status: built
release: next
from: a consumer
---

# The scaffold ships its first migration, `dotnet ef`, and a Tool that grants

Built: `dotnet levee new` pins `dotnet-ef` beside `levee.cli` at the EF Core Levee is built on, writes the design-time
factory beside the context and the first migration (`AddLeveeSchema()` alone, with `dotnet ef`'s own snapshot of the
scaffold's model), and the pipeline fixture proves that migration makes Levee's schema. Its Tool (`--tool`) runs the
owner's work whole: the migrations, Oxbow's tables, the roles the Hosts connect as (a password, where it's given one,
set only as it makes the role), then the modules, the credential leads and every role's grants in one transaction, the
drains' among them where a drain's login is named.

**Why:** an app's first deploy outside `dotnet levee dev` needed all of it written by hand from the docs (a trial's
"Tool, whole" was about a hundred lines), and every app writes it the same way. A drain's grants follow its login being
named, as the Host's and dev's do, rather than a probe of what the Tool composes, which no public shape says in a patch
release. Changing a password under running Hosts stays the deployment's step, so a rerun never locks one out.
