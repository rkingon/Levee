---
status: built
release: 0.17.1
from: a consumer
---

# The scaffold ships its first migration, `dotnet ef`, and a Tool that grants

Built: `dotnet levee new` pins `dotnet-ef` beside `levee.cli` at the EF Core Levee is built on, writes the design-time
factory beside the context and the first migration (`AddLeveeSchema()` alone, with `dotnet ef`'s own snapshot of the
scaffold's model), and the pipeline fixture proves that migration makes Levee's schema. Its Tool (`--tool`) runs the
owner's work whole: the migrations, Oxbow's tables, the roles the Hosts connect as (a password, where it's given one,
set only as it makes the role), then the modules, the credential leads and every role's grants in one transaction. No
drain's: the scaffold composes no `Levee.Events`, and the app adds the drains' role and `LeveeSchema.DrainGrants` with
the drain it composes, as the Host's start names them.

**Why:** an app's first deploy outside `dotnet levee dev` needed all of it written by hand from the docs (a trial's
"Tool, whole" was about a hundred lines), and every app writes it the same way. A drain's grants aren't
the scaffold's: given on a drain's login being named alone, a login left in the Tool's settings would read every
tenant's audit where no drain is composed, and what the Tool composes is said by no public shape an app reads in a
patch release (open in [a module composed by its references](a-module-composed-by-its-references.md)). Changing a password under running Hosts stays the deployment's step, so a rerun never locks one out.
