---
status: built
release: 0.30.0
from: DealerStack
---

# A record several modules' contracts carry (`[SharedRecord]`)

A record in a Contracts project marked `[SharedRecord]` is carried by the operations of any Contracts project that references
it. LEVEE104 judges it where it's declared, whether or not an operation there carries it, and each record it carries is marked
too; the catalog's start check admits the same.

**Why:** An app split into modules, each with its own Contracts project, declared the same five-field address in four of them,
with four mappers, and its phone apps got four identical types. A value from Kernel (a ZIP code) travelled; a record of several
didn't, from Kernel or from a Contracts project they all reference.

- **Marked, never any record a project references:** a constructor or a member of a record's own shows in its source alone, so
  the project carrying it can't judge it; and unmarked, one module's contract would take another's record by accident.
- **Contracts', not Kernel's:** the request was for a Kernel record. The wire reads a record by its parameters and runs none of
  its rules, so the domain's own type would arrive unchecked with nothing to show it. The domain keeps its type, and one mapper
  is where the check runs.
- **Every record it carries marked:** what may be carried is then said on each record, whichever way it's reached.
